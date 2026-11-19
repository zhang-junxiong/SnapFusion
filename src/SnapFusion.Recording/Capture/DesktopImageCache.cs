using System.Security.Cryptography;

namespace SnapFusion.Recording.Capture;

/// <summary>Owns the last desktop pixels before the separate pointer plane is composed.</summary>
internal sealed class DesktopImageCache : IDisposable
{
    private byte[]? desktop;

    internal byte[]? ReadFrame(long lastPresentTime, Func<byte[]> readDesktop, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // DXGI_OUTDUPL_FRAME_INFO: LastPresentTime is zero for pointer-only updates.
        // Their resource need not contain a new desktop image, including at startup.
        if (lastPresentTime != 0)
        {
            byte[] updated = readDesktop();
            if (desktop is not null) CryptographicOperations.ZeroMemory(desktop);
            desktop = updated;
        }
        cancellationToken.ThrowIfCancellationRequested();
        // Each caller composes the current pointer into a copy: moving/hiding it must
        // not leave a previously composed pointer in subsequent desktop frames.
        return desktop?.ToArray();
    }

    public void Dispose()
    {
        if (desktop is not null) CryptographicOperations.ZeroMemory(desktop);
        desktop = null;
    }
}
