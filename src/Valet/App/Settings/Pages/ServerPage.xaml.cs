using System.Net;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Valet.Logging;
// WinForms is enabled project-wide (tray); alias WPF types that collide with WinForms namesakes.
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace Valet.App.Settings.Pages;

public partial class ServerPage : Page
{
    private readonly Config _config;
    private bool _initializing = true;

    internal ServerPage(Config config)
    {
        _config = config;
        InitializeComponent();

        PortBox.Value = _config.HttpPort;
        CidrBox.Text = _config.AllowedCidr;
        TokenBox.Text = _config.AuthToken;

        PortBox.ValueChanged += (_, _) =>
        {
            if (_initializing) return;
            _config.HttpPort = Math.Clamp((int)Math.Round(PortBox.Value ?? 5009), 1, 65535);
            Save();
            RestartInfo.IsOpen = true;
        };

        _initializing = false;
    }

    private void CidrBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        var cidr = CidrBox.Text.Trim();
        try { _ = IPNetwork.Parse(cidr); }
        catch
        {
            ShowError($"Invalid CIDR: \"{cidr}\". Expected e.g. 192.168.69.0/24.");
            return;
        }
        ClearError();
        _config.AllowedCidr = cidr;
        Save();
        RestartInfo.IsOpen = true;
    }

    private void TokenBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        var token = TokenBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(token))
        {
            ShowError("Auth token cannot be empty. Use Regenerate to make a new one.");
            return;
        }
        ClearError();
        _config.AuthToken = token;
        Save();
        RestartInfo.IsOpen = true;
    }

    private void Regenerate_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            "Regenerate the auth token?\n\nHome Assistant will need the new token before it can call Valet again.",
            "Valet", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        Span<byte> buf = stackalloc byte[32];
        RandomNumberGenerator.Fill(buf);
        var token = Convert.ToHexString(buf).ToLowerInvariant();

        _initializing = true;
        TokenBox.Text = token;
        _initializing = false;

        ClearError();
        _config.AuthToken = token;
        Save();
        RestartInfo.IsOpen = true;
    }

    private void ShowError(string message)
    {
        ValidationInfo.Message = message;
        ValidationInfo.IsOpen = true;
    }

    private void ClearError() => ValidationInfo.IsOpen = false;

    private void Save()
    {
        try { _config.Save(); }
        catch (Exception ex)
        {
            Log.Error("Settings save (Server)", ex);
            MessageBox.Show($"Failed to save config:\n\n{ex.Message}", "Valet",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
