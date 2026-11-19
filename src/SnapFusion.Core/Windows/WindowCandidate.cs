using SnapFusion.Core.Geometry;

namespace SnapFusion.Core.Windows;

public sealed record WindowCandidate(nint Handle, PixelRect Bounds, bool IsChild);
