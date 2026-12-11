using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fototeka;

/// <summary>The app's icon (fototeka.ico, embedded) for its windows: taskbar, Alt+Tab, title bar.</summary>
public static class AppIcon
{
    static ImageSource? _icon;

    public static ImageSource? Get()
    {
        if (_icon != null) return _icon;
        try
        {
            using var s = typeof(AppIcon).Assembly.GetManifestResourceStream("fototeka.ico");
            if (s == null) return null;
            var decoder = new IconBitmapDecoder(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            // the largest frame: Windows scales it for the taskbar and Alt+Tab
            var frame = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            frame.Freeze();
            return _icon = frame;
        }
        catch { return null; }
    }
}
