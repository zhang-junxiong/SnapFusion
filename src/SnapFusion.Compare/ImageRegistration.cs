namespace SnapFusion.Compare;

public enum ComparisonAlignment { Original, Centered, Manual }
public enum ComparisonMode { SideBySide, Overlay, Swipe, Difference }
/// <summary>Half-open rectangle in original pixels, relative to the top-left of A.</summary>
public readonly record struct ComparisonRegion(int X, int Y, int Width, int Height);
public sealed record ComparisonOptions(ComparisonMode Mode = ComparisonMode.SideBySide,
    ComparisonAlignment Alignment = ComparisonAlignment.Original, int Threshold = 0,
    double Opacity = .5, double Split = .5, int OffsetX = 0, int OffsetY = 0, int PreviewEdge = 1600,
    ComparisonRegion[]? IgnoredRegions = null);
public sealed record ComparisonLayout(int Width, int Height, int AX, int AY, int BX, int BY, int OffsetX, int OffsetY);
public sealed record ComparisonMetrics(int CanvasWidth, int CanvasHeight, int FullWidth, int FullHeight,
    int OffsetX, int OffsetY, long ChangedPixels, long ComparedPixels, int MaximumDelta);
public sealed record ComparisonResult(int Width, int Height, byte[] Bgra32, ComparisonMetrics Metrics);

public static class ImageRegistration
{
    public const int MaximumInputPixels = 8_388_608;
    public const int MaximumIgnoredRegions = 32;
    public static void ValidateInput(int width, int height, int bytes)
    {
        if(width is < 1 or > 16384 || height is < 1 or > 16384 || (long)width*height>MaximumInputPixels || (long)width*height*4!=bytes)
            throw new ArgumentException("COMPARE_INPUT_LIMIT");
    }
    public static ComparisonLayout Resolve(int aw,int ah,int bw,int bh,ComparisonOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateInput(aw,ah,checked(aw*ah*4));ValidateInput(bw,bh,checked(bw*bh*4));
        if(!Enum.IsDefined(options.Mode)||!Enum.IsDefined(options.Alignment)||options.Threshold is <0 or >255||
            !double.IsFinite(options.Opacity)||options.Opacity is <0 or >1||!double.IsFinite(options.Split)||options.Split is <0 or >1||
            options.OffsetX is <-16384 or >16384||options.OffsetY is <-16384 or >16384||options.PreviewEdge!=0&&options.PreviewEdge is <64 or >2048)
            throw new ArgumentException("COMPARE_OPTIONS");
        if (options.IgnoredRegions is { } regions && (regions.Length > MaximumIgnoredRegions ||
            regions.Any(r => r.X is < -16384 or > 16384 || r.Y is < -16384 or > 16384 ||
                r.Width is < 1 or > 16384 || r.Height is < 1 or > 16384)))
            throw new ArgumentException("COMPARE_REGION_LIMIT");
        int dx=options.Alignment switch{ComparisonAlignment.Centered=>(int)Math.Floor((aw-bw)/2d),ComparisonAlignment.Manual=>options.OffsetX,_=>0};
        int dy=options.Alignment switch{ComparisonAlignment.Centered=>(int)Math.Floor((ah-bh)/2d),ComparisonAlignment.Manual=>options.OffsetY,_=>0};
        int left=Math.Min(0,dx),top=Math.Min(0,dy),width=Math.Max(aw,dx+bw)-left,height=Math.Max(ah,dy+bh)-top;
        if(width>16384||height>16384||(long)width*height>MaximumInputPixels||options.Mode==ComparisonMode.SideBySide&&width>8192)
            throw new ArgumentException("COMPARE_CANVAS_LIMIT");
        return new(width,height,-left,-top,dx-left,dy-top,dx,dy);
    }
}
