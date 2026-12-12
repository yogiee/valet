using System.Diagnostics;
using System.Windows.Forms;
using Valet.App.Settings;
using Valet.Kodi;
using Valet.Logging;
using Valet.Notify;
using Valet.Osd;
using Valet.Power;

namespace Valet.App;

internal sealed class TrayApplication : IDisposable
{
    private readonly Config _config;
    private readonly PowerActions _power;
    private readonly KodiController _kodi;
    private readonly LifecycleStateMachine _lifecycle;
    private readonly OsdController _osd;
    private readonly NotifyIcon _notifyIcon;
    private readonly ApplicationContext _context;
    private SettingsWindow? _settingsWindow;

    public TrayApplication(Config config, PowerActions power, KodiController kodi, LifecycleStateMachine lifecycle, OsdController osd)
    {
        _config = config;
        _power = power;
        _kodi = kodi;
        _lifecycle = lifecycle;
        _osd = osd;
        _context = new ApplicationContext();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Valet").Enabled = false;
        menu.Items.Add(new ToolStripSeparator());
        // Launch/focus block for many seconds — never on the UI thread, or the tray menu hangs.
        // Same path as HTTP /launch/kodi: exits Big Picture / minimizes Steam first, refuses mid-game.
        menu.Items.Add("Launch Kodi", image: null, (_, _) => RunBackground(() =>
        {
            var result = _lifecycle.LaunchKodi();
            if (result.Outcome == ActionOutcome.GameRunning)
                Toast.Show("Kodi not launched", Server.Endpoints.ActionMessage("launch", "kodi", result));
            return result.Ok;
        }));
        menu.Items.Add("Focus Kodi", image: null, (_, _) => RunBackground(() => _lifecycle.FocusKodi()));
        menu.Items.Add("Launch Steam (Big Picture)", image: null, (_, _) => SteamLauncher.LaunchBigPicture(_config.SteamPath));
        menu.Items.Add(new ToolStripSeparator());
        // SuspendNow now closes Kodi first (BeforeSuspend), so it blocks too.
        menu.Items.Add("Sleep now", image: null, (_, _) => RunBackground(() => { _power.SuspendNow(); return true; }));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Settings…", image: null, (_, _) => OpenSettings());
        menu.Items.Add("Open log folder", image: null, (_, _) => OpenLogFolder());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", image: null, (_, _) => ExitApplication());

        _notifyIcon = new NotifyIcon
        {
            Icon = AppResources.LoadTrayIcon(),
            Text = "Valet",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _notifyIcon.DoubleClick += (_, _) => OpenSettings();
    }

    public ApplicationContext MessageLoopContext => _context;

    private static void RunBackground(Func<bool> action) => _ = Task.Run(() =>
    {
        try { action(); }
        catch (Exception ex) { Log.Error("Tray action", ex); }
    });

    private void OpenSettings()
    {
        // The tray click runs on Valet's single STA thread, which is also the WPF dispatcher
        // thread, so the WPF window can be created and driven directly here.
        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == System.Windows.WindowState.Minimized)
                _settingsWindow.WindowState = System.Windows.WindowState.Normal;
            _settingsWindow.Activate();
            // Topmost flip yanks it in front of a fullscreen Kodi without leaving it pinned.
            _settingsWindow.Topmost = true;
            _settingsWindow.Topmost = false;
            return;
        }

        _settingsWindow = new SettingsWindow(_config, _osd);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private static void OpenLogFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{Log.Folder}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Error("OpenLogFolder", ex);
        }
    }

    private void ExitApplication()
    {
        _notifyIcon.Visible = false;
        _context.ExitThread();
    }

    public void Dispose()
    {
        _notifyIcon.Dispose();
        _context.Dispose();
        _settingsWindow?.Close();
    }
}
