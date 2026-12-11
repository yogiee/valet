using System.Windows;
using System.Windows.Controls;
using Valet.Logging;
using Valet.Osd;
// WinForms is enabled project-wide (tray); alias WPF types that collide with WinForms namesakes.
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;

namespace Valet.App.Settings.Pages;

public partial class OsdPage : Page
{
    private readonly Config _config;
    private readonly OsdController _osd;
    private bool _initializing = true;

    internal OsdPage(Config config, OsdController osd)
    {
        _config = config;
        _osd = osd;
        InitializeComponent();

        PositionPicker.ItemsSource = new[]
        {
            new SettingsComboItem("top-center", "Top center"),
            new SettingsComboItem("bottom-center", "Bottom center"),
            new SettingsComboItem("top-right", "Top right"),
            new SettingsComboItem("bottom-right", "Bottom right"),
        };

        OsdEnabledToggle.IsChecked = _config.OsdEnabled;
        PositionPicker.SelectedValue = NormalizePosition(_config.OsdPosition);
        TimeoutBox.Value = _config.OsdTimeoutMs;
        ScaleBox.Value = _config.OsdScale;
        PreviewButton.IsEnabled = _config.OsdEnabled;

        TimeoutBox.ValueChanged += (_, _) =>
        {
            if (_initializing) return;
            _config.OsdTimeoutMs = Math.Clamp((int)Math.Round(TimeoutBox.Value ?? 2000), 500, 10000);
            Save();
        };
        ScaleBox.ValueChanged += (_, _) =>
        {
            if (_initializing) return;
            _config.OsdScale = Math.Clamp(ScaleBox.Value ?? 1.0, 0.5, 3.0);
            Save();
        };

        _initializing = false;
    }

    private void OsdEnabledToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _config.OsdEnabled = OsdEnabledToggle.IsChecked == true;
        PreviewButton.IsEnabled = _config.OsdEnabled;
        Save();
    }

    private void PositionPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (PositionPicker.SelectedValue is string pos)
        {
            _config.OsdPosition = pos;
            Save();
        }
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        // Timeout applies live on every Show. Position and scale are read once, when the overlay
        // window is first created, so a position change won't move an already-shown preview until
        // Valet next recreates the window — the sample is still useful for timeout/visibility.
        _osd.Show(70, "-24.0 dB", muted: false);
    }

    private void Save()
    {
        try { _config.Save(); }
        catch (Exception ex)
        {
            Log.Error("Settings save (OSD)", ex);
            MessageBox.Show($"Failed to save config:\n\n{ex.Message}", "Valet",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string NormalizePosition(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "top-center" => "top-center",
        "bottom-center" => "bottom-center",
        "top-right" => "top-right",
        _ => "bottom-right",
    };
}
