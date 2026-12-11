using System.Windows;
using Valet.Logging;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;
// WinForms is enabled project-wide (tray) and injects `global using System.Windows.Forms;`, whose
// Application type collides with WPF's. Alias so the bare name means the WPF one here.
using Application = System.Windows.Application;

namespace Valet.App.Settings;

/// <summary>
/// Valet's process pumps a WinForms message loop (<see cref="System.Windows.Forms.Application.Run"/>)
/// and hosts WPF only as an island — the OSD overlay, and now the settings window. WPF-UI controls
/// resolve their brushes and styles via <c>DynamicResource</c> against
/// <see cref="System.Windows.Application.Current"/>.Resources, so we need a WPF
/// <see cref="System.Windows.Application"/> instance even though we never call its <c>Run()</c> —
/// the WinForms loop owns the thread and the shared dispatcher drives both.
/// </summary>
internal static class WpfTheme
{
    private static bool _initialized;

    /// <summary>
    /// Creates the WPF <see cref="System.Windows.Application"/> singleton (once), merges WPF-UI's
    /// control + theme dictionaries, and applies the dark Fluent theme. Call once on the STA thread
    /// before any WPF-UI window is created.
    /// </summary>
    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        try
        {
            if (Application.Current is null)
            {
                // OnExplicitShutdown: closing the settings window must never try to tear the
                // process down — the WinForms tray loop owns Valet's lifetime.
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new ControlsDictionary());
                app.Resources.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Dark });
            }

            // Seeding the dictionary alone doesn't push the theme through Frame-hosted
            // NavigationView pages; the manager API does, and tracks the system accent too.
            ApplicationThemeManager.Apply(ApplicationTheme.Dark);
        }
        catch (Exception ex)
        {
            // A theming failure must not stop the tray from coming up — the settings window
            // would just render unstyled.
            Log.Error("WpfTheme.Initialize", ex);
        }
    }
}
