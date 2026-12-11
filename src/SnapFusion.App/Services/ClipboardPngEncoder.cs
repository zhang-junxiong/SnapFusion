using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.History;

namespace SnapFusion.App.Services;

/// <summary>Fast lossless clipboard encoding for large, plain, straight BGRA screenshots.
/// Other formats, decoder metadata and file exports keep their existing WPF encoders.</summary>
internal static class ClipboardPngEncoder
{
    internal static bool CanUse(BitmapSource source) =>
        source.Format == PixelFormats.Bgra32 && source is not BitmapFrame &&
        (long)source.PixelWidth * source.PixelHeight is >= 2_000_000 and <= ImageTransfer.MaximumImagePixels;

    internal static byte[] Encode(BitmapSource source, CancellationToken token)
    {
        int width = source.PixelWidth, height = source.PixelHeight, stride = checked(width * 4);
        using var output = new MemoryStream();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8; header[9] = 6; // RGBA, 8 bits per component
        WriteChunk(output, "IHDR"u8, header);
        Span<byte> physical = stackalloc byte[9];
        BinaryPrimitives.WriteUInt32BigEndian(physical, (uint)Math.Clamp(Math.Round(source.DpiX / .0254), 0, uint.MaxValue));
        BinaryPrimitives.WriteUInt32BigEndian(physical[4..], (uint)Math.Clamp(Math.Round(source.DpiY / .0254), 0, uint.MaxValue));
        physical[8] = 1;
        WriteChunk(output, "pHYs"u8, physical);

        int idat = checked((int)output.Position);
        output.Write(new byte[4]);
        output.Write("IDAT"u8);
        int batch = Math.Min(height, Math.Max(1, 262144 / (stride + 1)));
        var bgra = new byte[checked(batch * stride)];
        var rows = new byte[checked(batch * (stride + 1))];
        using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (int y = 0; y < height; y += batch)
            {
                token.ThrowIfCancellationRequested();
                int count = Math.Min(batch, height - y);
                source.CopyPixels(new Int32Rect(0, y, width, count), bgra, stride, 0);
                for (int row = 0; row < count; row++)
                    FilterRow(bgra.AsSpan(row * stride, stride), rows.AsSpan(row * (stride + 1), stride + 1));
                zlib.Write(rows.AsSpan(0, count * (stride + 1)));
            }
        }
        token.ThrowIfCancellationRequested();
        int length = checked((int)output.Position - idat - 8);
        byte[] buffer = output.GetBuffer();
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(idat), length);
        WriteUInt32(output, PngValidation.Crc32(buffer.AsSpan(idat + 4, length + 4)));
        WriteChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static readonly Vector128<byte> SwapRedBlue = Vector128.Create(
        (byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);

    private static void FilterRow(ReadOnlySpan<byte> source, Span<byte> filtered)
    {
        // PNG Sub predicts each byte from the same component of the previous pixel.
        // Subtraction commutes with the BGRA→RGBA permutation, so it can be vectorized.
        filtered[0] = 1;
        Span<byte> dest = filtered[1..];
        dest[0] = source[2]; dest[1] = source[1]; dest[2] = source[0]; dest[3] = source[3];
        int x = 4;
        if (Vector128.IsHardwareAccelerated)
        {
            ref byte first = ref MemoryMarshal.GetReference(source);
            ref byte target = ref MemoryMarshal.GetReference(dest);
            for (; x <= source.Length - 16; x += 16)
            {
                var delta = Vector128.LoadUnsafe(ref first, (nuint)x) - Vector128.LoadUnsafe(ref first, (nuint)(x - 4));
                Vector128.Shuffle(delta, SwapRedBlue).StoreUnsafe(ref target, (nuint)x);
            }
        }
        for (; x < source.Length; x += 4)
        {
            dest[x] = (byte)(source[x + 2] - source[x - 2]);
            dest[x + 1] = (byte)(source[x + 1] - source[x - 3]);
            dest[x + 2] = (byte)(source[x] - source[x - 4]);
            dest[x + 3] = (byte)(source[x + 3] - source[x - 1]);
        }
    }

    private static void WriteChunk(MemoryStream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> value)
    {
        WriteUInt32(stream, (uint)value.Length);
        int start = checked((int)stream.Position);
        stream.Write(type); stream.Write(value);
        WriteUInt32(stream, PngValidation.Crc32(stream.GetBuffer().AsSpan(start, type.Length + value.Length)));
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }
}
