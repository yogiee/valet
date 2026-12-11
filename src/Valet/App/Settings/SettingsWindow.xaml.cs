using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Valet.App.Settings.Pages;
using Valet.Logging;
using Valet.Osd;
using Wpf.Ui.Controls;

namespace Valet.App.Settings;

public partial class SettingsWindow : FluentWindow
{
    internal SettingsWindow(Config config, OsdController osd)
    {
        InitializeComponent();

        try { Icon = AppResources.LoadAppIconImage(); } catch (Exception ex) { Log.Warn($"Settings icon failed: {ex.Message}"); }

        // Hand the NavigationView a page provider so TargetPageType navigation can build pages
        // that take Config/OsdController in their constructors. With this set, NavigationView's
        // built-in selection drives both content and side-pane highlight — no Click handlers.
        Nav.SetPageProviderService(new SettingsPageProvider(config, osd));

        // NavigationView's content host swallows PreviewMouseWheel before it reaches the page's
        // ScrollViewer. Catch it at the window level and route to the inner scroller manually.
        PreviewMouseWheel += OnPreviewMouseWheel;

        // Initial navigation must wait until the NavigationView is loaded — navigating from the
        // ctor throws inside NavigationView because the content host isn't wired yet.
        Loaded += (_, _) => Nav.Navigate(typeof(GeneralPage));
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        if (e.OriginalSource is not DependencyObject d) return;

        while (d is not null)
        {
            if (d is ScrollViewer sv && sv.ScrollableHeight > 0)
            {
                sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta);
                e.Handled = true;
                return;
            }
            d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d);
        }
    }
}
