namespace SnapFusion.Core.Geometry;

/// <summary>A point in physical pixels, including negative virtual-desktop coordinates.</summary>
public readonly record struct PixelPoint(int X, int Y);
