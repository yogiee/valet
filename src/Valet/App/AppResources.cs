using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Valet.App;

internal static class AppResources
{
    private static readonly Assembly Asm = typeof(AppResources).Assembly;

    public static Icon LoadTrayIcon()
    {
        using var s = Asm.GetManifestResourceStream("Valet.tray.ico")
            ?? throw new InvalidOperationException("Embedded resource 'Valet.tray.ico' not found");
        return new Icon(s);
    }

    public static Image LoadCoin128()
    {
        using var s = Asm.GetManifestResourceStream("Valet.coin128.png")
            ?? throw new InvalidOperationException("Embedded resource 'Valet.coin128.png' not found");
        var ms = new MemoryStream();
        s.CopyTo(ms);
        ms.Position = 0;
        return Image.FromStream(ms);
    }

    /// <summary>WPF window icon (ImageSource) decoded from the embedded tray .ico — picks its largest frame.</summary>
    public static ImageSource LoadAppIconImage()
    {
        var ms = ReadResource("Valet.tray.ico");
        var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
        frame.Freeze();
        return frame;
    }

    /// <summary>WPF ImageSource for the 128px coin logo (About page).</summary>
    public static ImageSource LoadCoin128Image()
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ReadResource("Valet.coin128.png");
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private static MemoryStream ReadResource(string logicalName)
    {
        using var s = Asm.GetManifestResourceStream(logicalName)
            ?? throw new InvalidOperationException($"Embedded resource '{logicalName}' not found");
        var ms = new MemoryStream();
        s.CopyTo(ms);
        ms.Position = 0;
        return ms;
    }
}
