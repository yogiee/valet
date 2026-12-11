using System.Diagnostics;
using System.Reflection;
using System.Windows.Controls;
using Valet.Logging;

namespace Valet.App.Settings.Pages;

public partial class AboutPage : Page
{
    public AboutPage()
    {
        InitializeComponent();

        try { IconImage.Source = AppResources.LoadCoin128Image(); }
        catch (Exception ex) { Log.Warn($"About icon failed: {ex.Message}"); }

        VersionLabel.Text = $"Version {GetAppVersion()}";
    }

    private static string GetAppVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrEmpty(info))
        {
            // Strip any git-hash suffix .NET appends to InformationalVersion (e.g. "0.1.8+abc1234").
            var plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }
        return asm.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    private void OpenLog_Click(object sender, System.Windows.RoutedEventArgs e) => OpenFolder(Log.Folder);

    private void OpenConfig_Click(object sender, System.Windows.RoutedEventArgs e) => OpenFolder(Config.ConfigDir);

    private static void OpenFolder(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Error("OpenFolder", ex);
        }
    }
}
