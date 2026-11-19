namespace SnapFusion.Core.Capture;

public interface ICaptureProvider
{
    Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default);
}
