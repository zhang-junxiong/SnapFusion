namespace SnapFusion.Recording.Capture;

public interface IRecordingCapture : IDisposable
{
    int Width { get; }
    int Height { get; }
    Captured? TryRead();
}
