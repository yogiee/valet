using Valet.App.Settings.Pages;
using Valet.Osd;
using Wpf.Ui.Abstractions;

namespace Valet.App.Settings;

/// <summary>
/// Bridges WPF-UI's NavigationView page resolution (TargetPageType-driven) to Valet's pages.
/// WallP backs the equivalent provider with a DI container; Valet has no container, so we map
/// each page type to a factory closed over the shared <see cref="Config"/> and
/// <see cref="OsdController"/>. A fresh instance per navigation means each page re-reads config
/// on construction and always shows current values.
/// </summary>
internal sealed class SettingsPageProvider : INavigationViewPageProvider
{
    private readonly Dictionary<Type, Func<object>> _factories;

    public SettingsPageProvider(Config config, OsdController osd)
    {
        _factories = new Dictionary<Type, Func<object>>
        {
            [typeof(GeneralPage)] = () => new GeneralPage(config),
            [typeof(ServerPage)]  = () => new ServerPage(config),
            [typeof(OsdPage)]     = () => new OsdPage(config, osd),
            [typeof(UpdatesPage)] = () => new UpdatesPage(config),
            [typeof(AboutPage)]   = () => new AboutPage(),
        };
    }

    public object? GetPage(Type pageType) =>
        _factories.TryGetValue(pageType, out var factory) ? factory() : null;
}
