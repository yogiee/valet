using System.IO;
using System.Windows;
using System.Windows.Controls;
using Valet.Logging;
// This project enables WinForms (for the tray), which injects `global using System.Windows.Forms;`.
// Alias the WPF types that collide with their WinForms namesakes so simple names stay unambiguous.
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using TextBox = System.Windows.Controls.TextBox;

namespace Valet.App.Settings.Pages;

public partial class GeneralPage : Page
{
    private readonly Config _config;
    private bool _initializing = true;

    internal GeneralPage(Config config)
    {
        _config = config;
        InitializeComponent();

        LaunchAtLogonToggle.IsChecked = AutostartTask.IsInstalled();
        KodiPathBox.Text = DisplayPath(_config.KodiPath);
        KodiUserBox.Text = _config.KodiHttpUsername;
        KodiPassBox.Password = _config.KodiHttpPassword;
        SteamPathBox.Text = DisplayPath(_config.SteamPath);
        MinimizeSteamToggle.IsChecked = _config.MinimizeSteamOnGameExit;
        GamingExitGraceBox.Value = _config.GamingExitGraceSec;

        BootDelayBox.Value = _config.BootDelaySec;
        WakeDelayBox.Value = _config.WakeDelaySec;
        FocusRetryBox.Value = _config.FocusRetrySec;
        KodiWaitBox.Value = _config.KodiWindowWaitSec;

        // NumberBox.ValueChanged's delegate signature varies by version; the (_, _) lambda
        // binds regardless. Changes to the restart-affecting delays raise the InfoBar.
        BootDelayBox.ValueChanged += (_, _) =>
        {
            if (_initializing) return;
            _config.BootDelaySec = Read(BootDelayBox, 0, 60);
            Save();
            RestartInfo.IsOpen = true;
        };
        WakeDelayBox.ValueChanged += (_, _) =>
        {
            if (_initializing) return;
            _config.WakeDelaySec = Read(WakeDelayBox, 0, 60);
            Save();
            RestartInfo.IsOpen = true;
        };
        FocusRetryBox.ValueChanged += (_, _) =>
        {
            if (_initializing) return;
            _config.FocusRetrySec = Read(FocusRetryBox, 0, 60);
            Save();
        };
        KodiWaitBox.ValueChanged += (_, _) =>
        {
            if (_initializing) return;
            _config.KodiWindowWaitSec = Read(KodiWaitBox, 0, 120);
            Save();
        };
        // Applies live — the lifecycle re-reads this each tick. No restart InfoBar.
        GamingExitGraceBox.ValueChanged += (_, _) =>
        {
            if (_initializing) return;
            _config.GamingExitGraceSec = Read(GamingExitGraceBox, 3, 10);
            Save();
        };

        _initializing = false;
    }

    private void LaunchAtLogonToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        var enable = LaunchAtLogonToggle.IsChecked == true;
        try
        {
            if (enable) AutostartTask.Install();
            else AutostartTask.Uninstall();
            _config.LaunchOnStartup = enable;
            Save();
        }
        catch (Exception ex)
        {
            Log.Warn($"AutostartTask update failed: {ex.Message}");
            MessageBox.Show(
                $"Couldn't update the logon task:\n\n{ex.Message}\n\n" +
                "Creating a highest-privilege logon task usually needs administrator rights.",
                "Valet", MessageBoxButton.OK, MessageBoxImage.Warning);
            // Snap the toggle back to the real registered state.
            _initializing = true;
            LaunchAtLogonToggle.IsChecked = AutostartTask.IsInstalled();
            _initializing = false;
        }
    }

    private void MinimizeSteamToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _config.MinimizeSteamOnGameExit = MinimizeSteamToggle.IsChecked == true;
        Save();
    }

    private void KodiPathBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _config.KodiPath = PathOrAuto(KodiPathBox.Text);
        Save();
    }

    private void SteamPathBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _config.SteamPath = PathOrAuto(SteamPathBox.Text);
        Save();
    }

    private void KodiUserBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _config.KodiHttpUsername = KodiUserBox.Text.Trim();
        Save();
    }

    private void KodiPassBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _config.KodiHttpPassword = KodiPassBox.Password; // don't trim — passwords can have spaces
        Save();
    }

    private void BrowseKodi_Click(object sender, RoutedEventArgs e)
    {
        if (Browse(KodiPathBox, "kodi.exe", "Locate kodi.exe"))
        {
            _config.KodiPath = PathOrAuto(KodiPathBox.Text);
            Save();
        }
    }

    private void BrowseSteam_Click(object sender, RoutedEventArgs e)
    {
        if (Browse(SteamPathBox, "steam.exe", "Locate steam.exe"))
        {
            _config.SteamPath = PathOrAuto(SteamPathBox.Text);
            Save();
        }
    }

    private bool Browse(TextBox target, string fileName, string title)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = title,
            Filter = $"{fileName}|{fileName}|All executables|*.exe",
            FileName = fileName,
            CheckFileExists = true,
        };
        var dir = Path.GetDirectoryName(target.Text);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;

        if (dlg.ShowDialog(Window.GetWindow(this)) == true)
        {
            target.Text = dlg.FileName;
            return true;
        }
        return false;
    }

    private void Save()
    {
        try { _config.Save(); }
        catch (Exception ex)
        {
            Log.Error("Settings save (General)", ex);
            MessageBox.Show($"Failed to save config:\n\n{ex.Message}", "Valet",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static int Read(Wpf.Ui.Controls.NumberBox box, int min, int max) =>
        Math.Clamp((int)Math.Round(box.Value ?? min), min, max);

    /// <summary>Config stores "auto" for the default path; show it as empty so the placeholder reads.</summary>
    private static string DisplayPath(string? value) =>
        string.Equals(value?.Trim(), "auto", StringComparison.OrdinalIgnoreCase) ? "" : (value ?? "");

    private static string PathOrAuto(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "auto" : text.Trim();
}
