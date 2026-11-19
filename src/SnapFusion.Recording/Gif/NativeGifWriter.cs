using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using SnapFusion.Recording.Png;

namespace SnapFusion.Recording.Gif;

[SupportedOSPlatform("windows")]
internal sealed unsafe class NativeGifWriter : IDisposable
{
    private readonly WicApartment apartment;
    private FileStream? output;
    private BoundedWicStream? boundedStream;
    private nint factory, encoder, stream, palette;
    private readonly uint width, height;
    private readonly uint[] optimizedColors = new uint[256];
    private readonly AdaptivePaletteMap mapper = new();
    private bool completed, faulted, disposed, globalPaletteSet;
    internal long OutputBytes { get; private set; }

    internal NativeGifWriter(string path, int width, int height, long maxBytes, ushort loopCount)
    {
        this.width = (uint)width; this.height = (uint)height;
        apartment = new WicApartment();
        try
        {
            // Root must supply a controlled job directory. CreateNew additionally preserves any existing destination.
            output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
            boundedStream = new BoundedWicStream(output, maxBytes, true);
            stream = Marshal.GetComInterfaceForObject<BoundedWicStream, IStream>(boundedStream);
            factory = WicInterop.CreateFactory();
            encoder = WicInterop.CreateEncoder(factory, new Guid("1f8a5601-7d4d-4cbd-9c82-1bc8d4eeb9a5"));
            Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, int>)WicInterop.Slot(encoder, 3))(encoder, stream, 2));
            nint created;
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)WicInterop.Slot(factory, 9))(factory, &created)); palette = created;
            nint metadata = 0;
            try
            {
                Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)WicInterop.Slot(encoder, 12))(encoder, &metadata));
                SetBytes(metadata, "/appext/Application", "NETSCAPE2.0"u8.ToArray());
                SetBytes(metadata, "/appext/Data", [3, 1, (byte)loopCount, (byte)(loopCount >> 8), 0]);
            }
            finally { WicInterop.Release(ref metadata); }
        }
        catch { Dispose(); throw; }
    }

    internal void CheckThread() => apartment.CheckThread();
    internal void Append(byte[] indexed, uint[] colors, int colorCount, byte[]? opaque, byte[]? previousOpaque, ushort delay, CancellationToken cancellationToken)
    {
        CheckReady(); cancellationToken.ThrowIfCancellationRequested();
        boundedStream!.Cancellation = cancellationToken;
        nint frame = 0, options = 0, metadata = 0; int transparentIndex = -1;
        try
        {
            if (opaque is null)
            {
                fixed (uint* p = colors)
                    Check(((delegate* unmanaged[Stdcall]<nint, uint*, uint, int>)WicInterop.Slot(palette, 4))(palette, p, (uint)colorCount));
            }
            else transparentIndex = Quantize(opaque, indexed, previousOpaque, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!globalPaletteSet)
            {
                Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)WicInterop.Slot(encoder, 7))(encoder, palette));
                globalPaletteSet = true;
            }
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, nint*, int>)WicInterop.Slot(encoder, 10))(encoder, &frame, &options));
            Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)WicInterop.Slot(frame, 3))(frame, options));
            Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)WicInterop.Slot(frame, 4))(frame, width, height));
            Guid format = WicInterop.Indexed8;
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, int>)WicInterop.Slot(frame, 6))(frame, &format));
            if (format != WicInterop.Indexed8) throw new InvalidDataException("GIF_INDEXED8_UNSUPPORTED");
            Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)WicInterop.Slot(frame, 8))(frame, palette));
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)WicInterop.Slot(frame, 13))(frame, &metadata));
            Set(metadata, "/grctlext/Delay", new PropVariant { Type = 18, UInt16 = delay });
            Set(metadata, "/grctlext/Disposal", new PropVariant { Type = 17, UInt8 = 1 });
            Set(metadata, "/grctlext/TransparencyFlag", new PropVariant { Type = 11, UInt16 = transparentIndex >= 0 ? ushort.MaxValue : (ushort)0 });
            if (transparentIndex >= 0) Set(metadata, "/grctlext/TransparentColorIndex", new PropVariant { Type = 17, UInt8 = (byte)transparentIndex });
            fixed (byte* p = indexed)
                Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, byte*, int>)WicInterop.Slot(frame, 10))(frame, height, width, (uint)indexed.Length, p));
            Check(((delegate* unmanaged[Stdcall]<nint, int>)WicInterop.Slot(frame, 12))(frame));
            cancellationToken.ThrowIfCancellationRequested(); OutputBytes = output!.Length;
        }
        catch { faulted = true; throw; }
        finally { WicInterop.Release(ref metadata); WicInterop.Release(ref options); WicInterop.Release(ref frame); }
    }
    private int Quantize(byte[] opaque, byte[] indexed, byte[]? previousOpaque, CancellationToken cancellationToken)
    {
        nint bitmap = 0; uint count = 0;
        fixed (byte* pixels = opaque)
        {
            try
            {
                Guid sourceFormat = WicInterop.Bgra32;
                Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, Guid*, uint, uint, byte*, nint*, int>)WicInterop.Slot(factory, 20))
                    (factory, width, height, &sourceFormat, width * 4, (uint)opaque.Length, pixels, &bitmap));
                Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, int, int>)WicInterop.Slot(palette, 5))(palette, bitmap, previousOpaque is null ? 256u : 255u, 0));
                cancellationToken.ThrowIfCancellationRequested();
                fixed (uint* colors = optimizedColors)
                    Check(((delegate* unmanaged[Stdcall]<nint, uint, uint*, uint*, int>)WicInterop.Slot(palette, 9))(palette, 256, colors, &count));
                if (count is < 1 or > 256) throw new InvalidDataException("GIF_PALETTE_SIZE");
            }
            finally { WicInterop.Release(ref bitmap); }
        }
        mapper.Map(optimizedColors, (int)count, opaque, indexed, cancellationToken);
        if (previousOpaque is null) return -1;
        if (count > 255) throw new InvalidDataException("GIF_PALETTE_SIZE");
        var current = MemoryMarshal.Cast<byte, uint>(opaque.AsSpan());
        var previous = MemoryMarshal.Cast<byte, uint>(previousOpaque.AsSpan());
        for (int i = 0; i < indexed.Length; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (current[i] == previous[i]) indexed[i] = (byte)count;
        }
        optimizedColors[count] = 0;
        fixed (uint* colors = optimizedColors)
            Check(((delegate* unmanaged[Stdcall]<nint, uint*, uint, int>)WicInterop.Slot(palette, 4))(palette, colors, count + 1));
        return (int)count;
    }

    internal void Complete(CancellationToken cancellationToken)
    {
        CheckReady(); cancellationToken.ThrowIfCancellationRequested(); boundedStream!.Cancellation = cancellationToken;
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint, int>)WicInterop.Slot(encoder, 11))(encoder));
            cancellationToken.ThrowIfCancellationRequested(); output!.Flush(flushToDisk: true);
            OutputBytes = output.Length; completed = true;
        }
        catch { faulted = true; throw; }
    }
    private void CheckReady()
    {
        apartment.CheckThread(); ObjectDisposedException.ThrowIf(disposed, this);
        if (faulted) throw new InvalidOperationException("GIF_ENCODER_FAILED");
        if (completed) throw new InvalidOperationException("GIF_ALREADY_COMPLETED");
    }
    public void Dispose()
    {
        if (disposed) return; apartment.CheckThread(); disposed = true;
        WicInterop.Release(ref encoder); WicInterop.Release(ref palette); WicInterop.Release(ref stream); WicInterop.Release(ref factory);
        try { output?.Dispose(); } finally { apartment.Dispose(); GC.KeepAlive(boundedStream); }
    }
    private void SetBytes(nint metadata, string name, byte[] bytes)
    {
        fixed (byte* p = bytes) Set(metadata, name, new PropVariant { Type = 0x1011, Count = (uint)bytes.Length, Data = (nint)p });
    }
    private void Set(nint metadata, string name, PropVariant value)
    {
        fixed (char* p = name)
            Check(((delegate* unmanaged[Stdcall]<nint, char*, PropVariant*, int>)WicInterop.Slot(metadata, 7))(metadata, p, &value));
    }
    private void Check(int hr) => WicInterop.Check(hr, "GIF_ENCODE", boundedStream);
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public ushort UInt16;
        [FieldOffset(8)] public byte UInt8;
        [FieldOffset(8)] public uint Count;
        [FieldOffset(16)] public nint Data;
    }
}
