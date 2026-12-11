using System.Windows;
using System.Windows.Controls;
using Valet.Logging;
using Valet.Update;
// WinForms is enabled project-wide (tray); alias WPF types that collide with WinForms namesakes.
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace Valet.App.Settings.Pages;

public partial class UpdatesPage : Page
{
    private readonly Config _config;
    private bool _initializing = true;

    internal UpdatesPage(Config config)
    {
        _config = config;
        InitializeComponent();

        ModePicker.ItemsSource = new[]
        {
            new SettingsComboItem("auto", "Install automatically (recommended)"),
            new SettingsComboItem("notify", "Notify me, install manually"),
            new SettingsComboItem("disabled", "Disabled"),
        };
        ChannelPicker.ItemsSource = new[]
        {
            new SettingsComboItem("stable", "Stable"),
            new SettingsComboItem("beta", "Beta"),
        };

        ModePicker.SelectedValue = NormalizeMode(_config.AutoUpdateMode);
        ChannelPicker.SelectedValue = NormalizeChannel(_config.AutoUpdateChannel);

        var interval = Math.Clamp(_config.AutoUpdateIntervalHours, 1, 24 * 7);
        UpdateNote.Text =
            "Updates are pulled from GitHub Releases and verified against the SHA256 in the release " +
            $"notes. Valet checks shortly after startup and every {interval}h. Automatic installs are " +
            "held back while Kodi is playing something or a game is running, and applied once the box " +
            "is idle — installing closes Kodi and restarts Valet. Under the logon task Valet is already " +
            "elevated, so no UAC prompt appears; launched by hand, Windows will ask you to approve one.";

        _initializing = false;
    }

    private void ModePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (ModePicker.SelectedValue is not string mode) return;
        _config.AutoUpdateMode = mode;
        // Keep the legacy flag consistent so a downgrade to <0.1.8 doesn't resurrect checks the
        // user just turned off.
        _config.AutoUpdateCheckOnStartup = mode != "disabled";
        Save();
    }

    private void ChannelPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (ChannelPicker.SelectedValue is not string channel) return;
        _config.AutoUpdateChannel = channel;
        Save();
    }

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        CheckButton.IsEnabled = false;
        CheckSpinner.Visibility = Visibility.Visible;
        var prevText = CheckButton.Content;

        try
        {
            using var checker = new UpdateChecker(_config);
            var result = await checker.CheckAsync().ConfigureAwait(true);

            switch (result.Status)
            {
                case UpdateStatus.UpToDate:
                    MessageBox.Show($"You're on the latest version ({result.CurrentVersion}).",
                        "Valet", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;

                case UpdateStatus.NoReleases:
                    MessageBox.Show("No releases on GitHub yet — there's nothing to update to.",
                        "Valet", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;

                case UpdateStatus.Error:
                    MessageBox.Show($"Update check failed:\n\n{result.ErrorMessage}",
                        "Valet", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;

                case UpdateStatus.Available:
                    var prompt = MessageBox.Show(
                        $"Valet {result.LatestTag} is available (you have {result.CurrentVersion}).\n\n" +
                        "Download and install now? Valet will close, install the new version, and restart automatically.",
                        "Valet", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (prompt != MessageBoxResult.Yes) return;

                    CheckButton.Content = "Downloading…";
                    var installerPath = await checker.DownloadAndInstallAsync(result).ConfigureAwait(true);
                    if (installerPath is null)
                    {
                        MessageBox.Show("Download or installer launch failed. See log for details.",
                            "Valet", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                    // On success the installer closes Valet via Restart Manager — nothing more to do.
                    return;
            }
        }
        catch (Exception ex)
        {
            Log.Error("CheckForUpdatesNow", ex);
            MessageBox.Show($"Unexpected error: {ex.Message}", "Valet",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            CheckButton.Content = prevText;
            CheckButton.IsEnabled = true;
            CheckSpinner.Visibility = Visibility.Collapsed;
        }
    }

    private void Save()
    {
        try { _config.Save(); }
        catch (Exception ex)
        {
            Log.Error("Settings save (Updates)", ex);
            MessageBox.Show($"Failed to save config:\n\n{ex.Message}", "Valet",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string NormalizeMode(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "notify" => "notify",
        "disabled" or "off" or "none" => "disabled",
        _ => "auto",
    };

    private static string NormalizeChannel(string? value) =>
        string.Equals(value?.Trim(), "beta", StringComparison.OrdinalIgnoreCase) ? "beta" : "stable";
}
