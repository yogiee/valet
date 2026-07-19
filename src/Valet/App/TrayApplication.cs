using System.Diagnostics;
using System.Windows.Forms;
using Valet.Kodi;
using Valet.Logging;
using Valet.Power;

namespace Valet.App;

internal sealed class TrayApplication : IDisposable
{
    private readonly Config _config;
    private readonly PowerActions _power;
    private readonly KodiController _kodi;
    private readonly LifecycleStateMachine _lifecycle;
    private readonly NotifyIcon _notifyIcon;
    private readonly ApplicationContext _context;
    private SettingsForm? _settingsForm;

    public TrayApplication(Config config, PowerActions power, KodiController kodi, LifecycleStateMachine lifecycle)
    {
        _config = config;
        _power = power;
        _kodi = kodi;
        _lifecycle = lifecycle;
        _context = new ApplicationContext();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Valet").Enabled = false;
        menu.Items.Add(new ToolStripSeparator());
        // Launch/focus block for many seconds — never on the UI thread, or the tray menu hangs.
        menu.Items.Add("Launch Kodi", image: null, (_, _) => RunBackground(() =>
            _kodi.LaunchAndFocus(
                TimeSpan.FromSeconds(Math.Max(1, _config.KodiWindowWaitSec)),
                TimeSpan.FromSeconds(Math.Max(1, _config.FocusRetrySec)))));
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
        if (_settingsForm is not null && !_settingsForm.IsDisposed)
        {
            _settingsForm.WindowState = FormWindowState.Normal;
            _settingsForm.BringToFront();
            _settingsForm.Activate();
            return;
        }

        _settingsForm = new SettingsForm(_config);
        _settingsForm.FormClosed += (_, _) => _settingsForm = null;
        _settingsForm.Show();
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
        _settingsForm?.Dispose();
    }
}
