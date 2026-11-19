using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App.Diagnostics;

/// <summary>Own deterministic scroll content for diagnostic/test capture. Never reads user content.</summary>
internal sealed class ScrollFixtureWindow : Window
{
    private readonly Grid surface = new();
    private readonly ScrollViewer scroll;
    public const double HeaderHeight = 36;
    public const double FooterHeight = 24;
    public static Color HeaderColor => Color.FromRgb(32, 176, 64);
    public static Color FooterColor => Color.FromRgb(48, 64, 208);

    public ScrollFixtureWindow(int contentHeight = 2400, bool texturedFixedBands = false, bool preservePhysicalPixels = false)
    {
        if (contentHeight is < 600 or > 8000) throw new ArgumentOutOfRangeException(nameof(contentHeight));
        TexturedFixedBands = texturedFixedBands;
        Title = "SnapFusion own scroll fixture";
        Width = 420; Height = 380; Left = 40; Top = 60;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        ShowActivated = false; ShowInTaskbar = false; Topmost = true;
        UseLayoutRounding = true; Background = Brushes.White;
        // Own test source only: ensure the expected pattern is actually painted before capture assertions.
        SourceInitialized += (_, _) => System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle)!.CompositionTarget.RenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        surface.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderHeight) });
        surface.RowDefinitions.Add(new RowDefinition());
        surface.RowDefinitions.Add(new RowDefinition { Height = new GridLength(FooterHeight) });
        surface.Children.Add(CreateBand(HeaderColor, (int)HeaderHeight));
        Pattern = CreatePattern(420, contentHeight);
        var image = new Image { Source = Pattern, Width = 420, Height = contentHeight, Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Left };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        scroll = new ScrollViewer
        {
            Content = image, CanContentScroll = false, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Background = Brushes.White,
            PanningMode = PanningMode.None, IsDeferredScrollingEnabled = false
        };
        Grid.SetRow(scroll, 1); surface.Children.Add(scroll);
        var footer = CreateBand(FooterColor, (int)FooterHeight);
        Grid.SetRow(footer, 2); surface.Children.Add(footer); Content = surface;
        if (preservePhysicalPixels)
        {
            void KeepPixelGrid()
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                // Keep the independent 420 x 380 pixel golden fixture identical at every desktop scale.
                surface.LayoutTransform = new ScaleTransform(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY);
                Width = 420 / dpi.DpiScaleX; Height = 380 / dpi.DpiScaleY;
            }
            SourceInitialized += (_, _) => KeepPixelGrid();
            Loaded += (_, _) => KeepPixelGrid();
            DpiChanged += (_, args) =>
            {
                if (ReferenceEquals(args.OriginalSource, this)) Dispatcher.BeginInvoke(new Action(KeepPixelGrid));
            };
        }
    }

    public BitmapSource Pattern { get; }
    public bool TexturedFixedBands { get; }
    public double CurrentOffset => scroll.VerticalOffset;
    public double MaximumOffset => scroll.ScrollableHeight;
    public PixelRect CaptureBounds => BoundsOf(surface);
    public PixelRect ViewportBounds => BoundsOf(scroll);
    public Point ContentPointToScreen(Point point) => surface.PointToScreen(point);
    public double ContentHeight => surface.ActualHeight;
    public void ScrollTo(double offset) => scroll.ScrollToVerticalOffset(offset);

    private FrameworkElement CreateBand(Color color, int height)
    {
        if (!TexturedFixedBands) return new Border { Background = new SolidColorBrush(color) };
        const int width = 420;
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            bool alternate = (x / 9 & 1) != 0;
            int i = (y * width + x) * 4;
            pixels[i] = alternate ? (byte)(255 - color.B) : color.B;
            pixels[i + 1] = alternate ? (byte)(255 - color.G) : color.G;
            pixels[i + 2] = alternate ? (byte)(255 - color.R) : color.R;
            pixels[i + 3] = 255;
        }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        var image = new Image { Source = bitmap, Width = width, Height = height, Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Left };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        return image;
    }

    private static PixelRect BoundsOf(FrameworkElement element)
    {
        // Leave a two-DIP margin inside the client area to avoid non-client rounding edges.
        Point start = element.PointToScreen(new Point(2, 2));
        Point end = element.PointToScreen(new Point(element.ActualWidth - 2, element.ActualHeight - 2));
        return PixelRect.FromEdges((int)Math.Ceiling(start.X), (int)Math.Ceiling(start.Y), (int)Math.Floor(end.X), (int)Math.Floor(end.Y));
    }

    private static BitmapSource CreatePattern(int width, int height)
    {
        byte[] pixels = new byte[checked(width * height * 4)];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int offset = (y * width + x) * 4;
                pixels[offset] = (byte)(24 + (y / 7 * 37 + x / 19 * 23) % 208);
                pixels[offset + 1] = (byte)(24 + (y / 13 * 71 + x / 23 * 11) % 208);
                pixels[offset + 2] = (byte)(24 + (y / 17 * 47 + x / 11 * 17) % 208);
                pixels[offset + 3] = 255;
            }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze(); return bitmap;
    }
}
