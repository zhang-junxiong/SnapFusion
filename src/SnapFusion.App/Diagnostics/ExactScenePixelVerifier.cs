using System.Numerics;
using System.Runtime.InteropServices;
using SnapFusion.Core.Capture;

namespace SnapFusion.App.Diagnostics;

/// <summary>Diagnostic-only exact oracle; returns the row-major pixel index of the first mismatch, or -1.</summary>
internal static class ExactScenePixelVerifier
{
    internal static int FindFirstMismatch(CaptureFrame frame, PixelColor expected, int border = 8)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(border);
        if (border > frame.Width / 2 || border > frame.Height / 2) throw new ArgumentOutOfRangeException(nameof(border));
        uint packed = BitConverter.IsLittleEndian
            ? expected.B | (uint)expected.G << 8 | (uint)expected.R << 16 | (uint)expected.A << 24
            : expected.A | (uint)expected.R << 8 | (uint)expected.G << 16 | (uint)expected.B << 24;
        var expectedVector = new Vector<uint>(packed);
        int columns = frame.Width - 2 * border;
        for (int y = border; y < frame.Height - border; y++)
        {
            ReadOnlySpan<uint> row = MemoryMarshal.Cast<byte, uint>(frame.Bgra32.AsSpan(y * frame.Stride + border * 4, columns * 4));
            int x = 0;
            if (Vector.IsHardwareAccelerated)
            {
                for (; x <= row.Length - Vector<uint>.Count; x += Vector<uint>.Count)
                {
                    if (Vector.EqualsAll(new Vector<uint>(row.Slice(x, Vector<uint>.Count)), expectedVector)) continue;
                    for (int lane = 0; lane < Vector<uint>.Count; lane++)
                        if (row[x + lane] != packed) return y * frame.Width + x + lane + border;
                }
            }
            for (; x < row.Length; x++)
                if (row[x] != packed) return y * frame.Width + x + border;
        }
        return -1;
    }
}
