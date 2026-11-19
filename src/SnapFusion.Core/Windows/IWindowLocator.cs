using SnapFusion.Core.Geometry;

namespace SnapFusion.Core.Windows;

public interface IWindowLocator
{
    IReadOnlyList<WindowCandidate> FindCandidates(PixelPoint physicalPixel, bool includeInvisibleBorders = false);
}
