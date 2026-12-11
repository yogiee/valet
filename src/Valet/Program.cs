using System.Diagnostics;
using System.Windows.Forms;
using Valet.App;
using Valet.App.Settings;
using Valet.Kodi;
using Valet.Logging;
using Valet.Native;
using Valet.Notify;
using Valet.Osd;
using Valet.Power;
using Valet.Server;
using Valet.Update;

namespace Valet;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Global\Valet.SingleInstance";

    [STAThread]
    private static int Main()
    {
        using var mutex = new Mutex(initiallyOwned: true, name: SingleInstanceMutexName, out var createdNew);
        if (!createdNew) return 0;

        Log.Info($"Valet starting (pid={Process.GetCurrentProcess().Id})");

        Toast.EnsureRegistered();

        ApplicationConfiguration.Initialize();

        // Stand up a WPF Application (without running its loop — the WinForms loop below owns the
        // thread) so the Fluent settings window's WPF-UI controls resolve their theme resources.
        WpfTheme.Initialize();

        var config = Config.Load();
        Log.Info($"Config loaded from {Config.ConfigPath} (port={config.HttpPort}, cidr={config.AllowedCidr})");

        // Without this, Windows refuses our SetForegroundWindow calls outright.
        Foreground.DisableLockTimeout();

        var power = new PowerActions();

        var kodi = new KodiController(() => config.KodiPath);
        using var steam = new SteamWatcher();
        using var steamGame = new SteamRunningGame();
        using var powerEvents = new PowerEvents();
        using var lifecycle = new LifecycleStateMachine(config, kodi, steam, steamGame, powerEvents);
        using var kodiRpc = new KodiJsonRpc(config);
        using var osd = new OsdController(config);

        // Prefer Application.Quit over WM_CLOSE when shutting Kodi down.
        kodi.RpcQuit = kodiRpc.TryQuit;
        // Any Valet-initiated suspend closes Kodi cleanly first; if the suspend then doesn't
        // happen, bring Kodi back rather than leaving the box awake with nothing on screen.
        power.BeforeSuspend = lifecycle.PrepareForSleep;
        power.SuspendAborted = lifecycle.AbortSleepPrep;

        var auth = new Auth(config.AuthToken, config.AllowedCidr);
        var endpoints = new Endpoints(power, lifecycle, kodiRpc, osd, steamGame);

        using var server = new HttpServer(config.HttpPort, endpoints, auth);
        server.Start();

        // "Busy" = anything a user would be annoyed to have interrupted by a Kodi restart.
        using var updates = new UpdateService(config, async () =>
        {
            if (lifecycle.State == LifecycleState.Gaming) return true;
            if (!lifecycle.IsKodiRunning) return false;
            var (activity, _) = await kodiRpc.ProbeActivityAsync().ConfigureAwait(false);
            // "unknown" means Kodi's RPC didn't answer — don't gamble, treat it as in use.
            return activity is "playing_video" or "playing_audio" or "unknown";
        });
        updates.Start();

        using var tray = new TrayApplication(config, power, kodi, lifecycle, osd);
        Application.Run(tray.MessageLoopContext);

        Foreground.RestoreLockTimeout();
        Log.Info("Valet stopping");
        return 0;
    }

}
