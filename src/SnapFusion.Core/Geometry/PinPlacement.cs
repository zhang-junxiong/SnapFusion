namespace SnapFusion.Core.Geometry;

/// <summary>Initial physical placement of a full-resolution pin within work area and surface limits.</summary>
public readonly record struct PinPlacement(PixelRect Bounds, double Zoom)
{
    public static PinPlacement Fit(int imageWidth, int imageHeight, PixelPoint origin, PixelRect workArea, long maximumSurfacePixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(imageWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(imageHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumSurfacePixels);
        if (workArea.IsEmpty) throw new ArgumentException("A visible work area is required.", nameof(workArea));
        double zoom = Math.Min(1, Math.Min((double)Math.Min(workArea.Width, 32767) / imageWidth,
            (double)Math.Min(workArea.Height, 32767) / imageHeight));
        zoom = Math.Min(zoom, Math.Sqrt((double)maximumSurfacePixels / imageWidth / imageHeight));
        // Rounding each physical axis can exceed the continuous area bound.
        if (Area(zoom) > maximumSurfacePixels)
        {
            double low = 0, high = zoom;
            for (int step = 0; step < 64; step++)
            {
                double middle = low + (high - low) / 2;
                if (Area(middle) <= maximumSurfacePixels) low = middle; else high = middle;
            }
            zoom = low;
        }
        int width = Axis(imageWidth, zoom), height = Axis(imageHeight, zoom);
        return new(new PixelRect(Math.Clamp(origin.X, workArea.X, workArea.Right - width),
            Math.Clamp(origin.Y, workArea.Y, workArea.Bottom - height), width, height), zoom);

        long Area(double scale) => (long)Axis(imageWidth, scale) * Axis(imageHeight, scale);
        static int Axis(int length, double scale) => Math.Max(1, (int)Math.Round(length * scale));
    }
}
