namespace SnapFusion.Core.Geometry;

/// <summary>Convert only at the boundary of one window. Mixed-DPI desktops have no global DIP space.</summary>
public static class DpiTransform
{
    public static (double X, double Y) PhysicalToLocalDip(PixelPoint point, PixelPoint windowOrigin,
        double dpiX, double dpiY)
    {
        ValidateDpi(dpiX);
        ValidateDpi(dpiY);
        return (((double)point.X - windowOrigin.X) * 96 / dpiX,
            ((double)point.Y - windowOrigin.Y) * 96 / dpiY);
    }

    public static PixelPoint LocalDipToPhysical(double x, double y, PixelPoint windowOrigin,
        double dpiX, double dpiY)
    {
        ValidateDpi(dpiX);
        ValidateDpi(dpiY);
        if (!double.IsFinite(x) || !double.IsFinite(y))
            throw new ArgumentOutOfRangeException(nameof(x), "DIP coordinates must be finite.");
        return new PixelPoint(checked((int)Math.Round(windowOrigin.X + x * dpiX / 96, MidpointRounding.AwayFromZero)),
            checked((int)Math.Round(windowOrigin.Y + y * dpiY / 96, MidpointRounding.AwayFromZero)));
    }

    private static void ValidateDpi(double dpi)
    {
        if (!double.IsFinite(dpi) || dpi <= 0)
            throw new ArgumentOutOfRangeException(nameof(dpi), "DPI must be finite and positive.");
    }
}
