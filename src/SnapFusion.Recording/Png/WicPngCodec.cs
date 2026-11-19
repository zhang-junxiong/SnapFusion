using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;

namespace SnapFusion.Recording.Png;

public sealed record PngFrame(int Width, int Height, byte[] Bgra32);

[SupportedOSPlatform("windows")]
public static unsafe class WicPngCodec
{
    public const int MaxPixels = 16 * 1024 * 1024;
    public const int MaxBytes = 64 * 1024 * 1024;
    private static readonly Guid PngContainer = new("1b7cfaf4-713f-473c-bbcd-6137425faeaf");
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] EncodeBgra(int width, int height, byte[] bgra32, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bgra32); cancellationToken.ThrowIfCancellationRequested();
        int size = ValidateDimensions(width, height);
        if (bgra32.Length != size) throw new ArgumentException("PNG_BGRA_LENGTH", nameof(bgra32));
        using var apartment = new WicApartment();
        using var output = new MemoryStream();
        var stream = new BoundedWicStream(output, MaxBytes, true) { Cancellation = cancellationToken };
        nint factory = 0, encoder = 0, nativeStream = 0, frame = 0, options = 0;
        try
        {
            factory = WicInterop.CreateFactory(); encoder = WicInterop.CreateEncoder(factory, PngContainer);
            nativeStream = Marshal.GetComInterfaceForObject<BoundedWicStream, IStream>(stream);
            Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, int>)WicInterop.Slot(encoder, 3))(encoder, nativeStream, 2));
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, nint*, int>)WicInterop.Slot(encoder, 10))(encoder, &frame, &options));
            Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)WicInterop.Slot(frame, 3))(frame, options));
            Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)WicInterop.Slot(frame, 4))(frame, (uint)width, (uint)height));
            Guid format = WicInterop.Bgra32;
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, int>)WicInterop.Slot(frame, 6))(frame, &format));
            if (format != WicInterop.Bgra32) throw new InvalidDataException("PNG_BGRA_UNSUPPORTED");
            fixed (byte* p = bgra32)
                Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, byte*, int>)WicInterop.Slot(frame, 10))(frame, (uint)height, (uint)(width * 4), (uint)size, p));
            Check(((delegate* unmanaged[Stdcall]<nint, int>)WicInterop.Slot(frame, 12))(frame));
            Check(((delegate* unmanaged[Stdcall]<nint, int>)WicInterop.Slot(encoder, 11))(encoder));
            cancellationToken.ThrowIfCancellationRequested(); return output.ToArray();
        }
        finally
        {
            WicInterop.Release(ref options); WicInterop.Release(ref frame); WicInterop.Release(ref encoder);
            WicInterop.Release(ref nativeStream); WicInterop.Release(ref factory); GC.KeepAlive(stream);
        }
        void Check(int hr) => WicInterop.Check(hr, "PNG_ENCODE", stream);
    }

    public static PngFrame DecodePng(byte[] png, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(png); cancellationToken.ThrowIfCancellationRequested();
        (int expectedWidth, int expectedHeight) = ValidatePng(png, cancellationToken);
        using var apartment = new WicApartment();
        using var input = new MemoryStream(png, writable: false);
        var stream = new BoundedWicStream(input, png.Length, false) { Cancellation = cancellationToken };
        nint factory = 0, nativeStream = 0, decoder = 0, frame = 0, converter = 0;
        try
        {
            factory = WicInterop.CreateFactory(); nativeStream = Marshal.GetComInterfaceForObject<BoundedWicStream, IStream>(stream);
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, nint*, int>)WicInterop.Slot(factory, 4))(factory, nativeStream, 0, 0, &decoder));
            Guid format; Check(((delegate* unmanaged[Stdcall]<nint, Guid*, int>)WicInterop.Slot(decoder, 5))(decoder, &format));
            if (format != PngContainer) throw new InvalidDataException("PNG_CONTAINER");
            uint count; Check(((delegate* unmanaged[Stdcall]<nint, uint*, int>)WicInterop.Slot(decoder, 12))(decoder, &count));
            if (count != 1) throw new InvalidDataException("PNG_FRAME_COUNT");
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)WicInterop.Slot(decoder, 13))(decoder, 0, &frame));
            uint width, height;
            Check(((delegate* unmanaged[Stdcall]<nint, uint*, uint*, int>)WicInterop.Slot(frame, 3))(frame, &width, &height));
            if (width != expectedWidth || height != expectedHeight) throw new InvalidDataException("PNG_DIMENSION_MISMATCH");
            byte[] output = new byte[ValidateDimensions(expectedWidth, expectedHeight)];
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)WicInterop.Slot(factory, 10))(factory, &converter));
            format = WicInterop.Bgra32;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, Guid*, uint, nint, double, uint, int>)WicInterop.Slot(converter, 8))(converter, frame, &format, 0, 0, 0, 0));
            fixed (byte* p = output)
                Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, byte*, int>)WicInterop.Slot(converter, 7))(converter, 0, width * 4, (uint)output.Length, p));
            cancellationToken.ThrowIfCancellationRequested(); return new PngFrame(expectedWidth, expectedHeight, output);
        }
        catch (COMException error) { throw new InvalidDataException("PNG_DECODE_FAILED", error); }
        finally
        {
            WicInterop.Release(ref converter); WicInterop.Release(ref frame); WicInterop.Release(ref decoder);
            WicInterop.Release(ref nativeStream); WicInterop.Release(ref factory); GC.KeepAlive(stream);
        }
        void Check(int hr) => WicInterop.Check(hr, "PNG_DECODE", stream);
    }

    internal static int ValidateDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels) throw new InvalidDataException("PNG_PIXEL_BUDGET");
        return checked(width * height * 4);
    }

    private static (int Width, int Height) ValidatePng(byte[] png, CancellationToken cancellationToken)
    {
        if (png.Length is < 45 or > MaxBytes || !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new InvalidDataException("PNG_SIGNATURE_OR_SIZE");
        int offset = 8, width = 0, height = 0; bool imageData = false, ended = false;
        while (offset <= png.Length - 12)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint rawLength = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4));
            if (rawLength > png.Length - offset - 12) throw new InvalidDataException("PNG_CHUNK_LENGTH");
            int length = (int)rawLength; ReadOnlySpan<byte> name = png.AsSpan(offset + 4, 4);
            uint crc = uint.MaxValue;
            for (int index = offset + 4; index < offset + 8 + length; index++)
            {
                if ((index & 65535) == 0) cancellationToken.ThrowIfCancellationRequested();
                crc = CrcTable[(crc ^ png[index]) & 255] ^ (crc >> 8);
            }
            if (~crc != BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset + length + 8, 4)))
                throw new InvalidDataException("PNG_CHUNK_CRC");
            if (offset == 8)
            {
                if (!name.SequenceEqual("IHDR"u8) || length != 13) throw new InvalidDataException("PNG_IHDR");
                uint w = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4)), h = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4));
                if (w > int.MaxValue || h > int.MaxValue) throw new InvalidDataException("PNG_PIXEL_BUDGET");
                width = (int)w; height = (int)h; ValidateDimensions(width, height);
            }
            else if (name.SequenceEqual("IHDR"u8)) throw new InvalidDataException("PNG_DUPLICATE_IHDR");
            if (name.SequenceEqual("acTL"u8)) throw new InvalidDataException("PNG_ANIMATION_UNSUPPORTED");
            if (name.SequenceEqual("IDAT"u8)) imageData = true;
            if (name.SequenceEqual("IEND"u8))
            {
                if (length != 0 || offset + 12 != png.Length) throw new InvalidDataException("PNG_TRAILER");
                ended = true; break;
            }
            offset += length + 12;
        }
        if (!ended || !imageData) throw new InvalidDataException("PNG_INCOMPLETE");
        return (width, height);
    }

    private static uint[] BuildCrcTable()
    {
        uint[] table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint crc = i;
            for (int bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? 0xedb88320 ^ (crc >> 1) : crc >> 1;
            table[i] = crc;
        }
        return table;
    }
}
