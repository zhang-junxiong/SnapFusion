using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapFusion.App;

/// <summary>The same authored mark is used in product chrome, apphost and the tray.</summary>
internal static class BrandIdentity
{
    private static readonly BitmapImage mark = Load();

    private static BitmapImage Load()
    {
        var bitmap = new BitmapImage(new Uri("pack://application:,,,/SnapFusion;component/Assets/SnapFusion.png"));
        bitmap.Freeze();
        return bitmap;
    }

    internal static Image CreateMark(double size)
    {
        var image = new Image { Source = mark, Width = size, Height = size, Stretch = Stretch.Uniform,
            IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }
}
