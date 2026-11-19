using System.Security.Cryptography;

namespace SnapFusion.Recording.Capture;

/// <summary>Selects source frames without consuming a later frame before the first output is committed.</summary>
public static class CaptureFrameSelector
{
    public static Captured? Read(Func<Captured?> read, bool isFirstOutput, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(read);
        Captured? selected = null;
        try
        {
            // The caller derives this flag from successfully committed output, not a read attempt.
            // Subsequent output may drain the two-frame WGC pool to keep recording latency bounded.
            for (int i = 0; i < (isFirstOutput ? 1 : 2); i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Captured? next = read();
                if (next is null) break;
                if (selected is not null) CryptographicOperations.ZeroMemory(selected.Pixels);
                selected = next;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return selected;
        }
        catch
        {
            if (selected is not null) CryptographicOperations.ZeroMemory(selected.Pixels);
            throw;
        }
    }
}
