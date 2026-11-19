using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SnapFusion.Recording.Capture;

// Handwritten minimal public WGC/D3D11 ABI; no SDK projection or native third-party binaries.
[SupportedOSPlatform("windows10.0.19041")]
public sealed unsafe class WgcCapture : IRecordingCapture
{
    private nint device, context, winrtDevice, item, pool, session, staging;
    private bool initialized;
    private int stageWidth, stageHeight;
    private readonly int owner = Environment.CurrentManagedThreadId;
    public int Width { get; }
    public int Height { get; }
    public WgcCapture(nint handle, bool captureCursor, bool monitor = false) : this(handle, captureCursor, monitor, false) { }

    // Test-only initialization variant. The public/product path remains unchanged until native
    // first-frame evidence proves this different ordering solves the startup cursor failure.
    internal WgcCapture(nint handle, bool captureCursor, bool monitor, bool primeCursorBeforeStart)
    {
        nint factory = 0, dxgi = 0, session2 = 0;
        try
        {
            Check(RoInitialize(1)); initialized = true;
            factory = Factory("Windows.Graphics.Capture.GraphicsCaptureSession", new("2224a540-5974-49aa-b232-0882536f4cb5"));
            byte supported = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, byte*, int>)Slot(factory, 6))(factory, &supported));
            if (supported == 0) throw new NotSupportedException("WGC_UNSUPPORTED");
            Release(ref factory);
            Check(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out device, out _, out context));
            dxgi = Query(device, new("54ec77fa-1377-44e6-8c32-88fd5f44c84c"));
            Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out winrtDevice));
            factory = Factory("Windows.Graphics.Capture.GraphicsCaptureItem", new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356"));
            Guid itemIid = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
            nint created = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)Slot(factory, monitor ? 4 : 3))(factory, handle, &itemIid, &created)); item = created;
            Size size;
            Check(((delegate* unmanaged[Stdcall]<nint, Size*, int>)Slot(item, 7))(item, &size));
            ValidateSize(size.Width, size.Height); Width = size.Width; Height = size.Height;
            Release(ref factory);
            factory = Factory("Windows.Graphics.Capture.Direct3D11CaptureFramePool", new("589b103f-6bbc-5df5-a991-02e28b3b66d5"));
            Check(((delegate* unmanaged[Stdcall]<nint, nint, int, int, Size, nint*, int>)Slot(factory, 6))(factory, winrtDevice, 87, 2, size, &created)); pool = created;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(pool, 10))(pool, item, &created)); session = created;
            session2 = Query(session, new("2c39ae40-7d2e-5044-804e-8b6799d4cf9e"));
            if (captureCursor && primeCursorBeforeStart)
                Check(((delegate* unmanaged[Stdcall]<nint, byte, int>)Slot(session2, 7))(session2, 0));
            Check(((delegate* unmanaged[Stdcall]<nint, byte, int>)Slot(session2, 7))(session2, captureCursor ? (byte)1 : (byte)0));
            Check(((delegate* unmanaged[Stdcall]<nint, int>)Slot(session, 6))(session));
        }
        catch { Dispose(); throw; }
        finally { Release(ref factory); Release(ref dxgi); Release(ref session2); }
    }

    public Captured? TryRead()
    {
        if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("CAPTURE_THREAD");
        ObjectDisposedException.ThrowIf(pool == 0, this);
        nint frame = 0, surface = 0, access = 0, texture = 0;
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(pool, 7))(pool, &frame));
            if (frame == 0) return null;
            Size size;
            Check(((delegate* unmanaged[Stdcall]<nint, Size*, int>)Slot(frame, 8))(frame, &size));
            ValidateSize(size.Width, size.Height);
            if (size.Width != Width || size.Height != Height) throw new InvalidOperationException("CAPTURE_SIZE_CHANGED");
            long timestamp;
            Check(((delegate* unmanaged[Stdcall]<nint, long*, int>)Slot(frame, 7))(frame, &timestamp));
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(frame, 6))(frame, &surface));
            access = Query(surface, new("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1"));
            Guid textureIid = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(access, 3))(access, &textureIid, &texture));
            TextureDesc desc;
            ((delegate* unmanaged[Stdcall]<nint, TextureDesc*, void>)Slot(texture, 10))(texture, &desc);
            if (desc.Width < size.Width || desc.Height < size.Height || desc.Format != 87 || desc.SampleCount != 1) throw new InvalidDataException("CAPTURE_TEXTURE");
            ValidateSize((int)desc.Width, (int)desc.Height);
            if (stageWidth != desc.Width || stageHeight != desc.Height)
            {
                Release(ref staging);
                desc.Usage = 3; desc.BindFlags = 0; desc.CpuAccessFlags = 0x20000; desc.MiscFlags = 0;
                nint created;
                Check(((delegate* unmanaged[Stdcall]<nint, TextureDesc*, nint, nint*, int>)Slot(device, 5))(device, &desc, 0, &created)); staging = created;
                stageWidth = (int)desc.Width; stageHeight = (int)desc.Height;
            }
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)Slot(context, 47))(context, staging, texture);
            Mapped mapped;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, Mapped*, int>)Slot(context, 14))(context, staging, 0, 1, 0, &mapped));
            try
            {
                int stride = checked(size.Width * 4);
                if (mapped.RowPitch < stride) throw new InvalidDataException("CAPTURE_PITCH");
                byte[] pixels = new byte[checked(stride * size.Height)];
                for (int y = 0; y < size.Height; y++) Marshal.Copy(mapped.Data + checked((int)mapped.RowPitch * y), pixels, y * stride, stride);
                return new(size.Width, size.Height, timestamp, pixels);
            }
            finally { ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)Slot(context, 15))(context, staging, 0); }
        }
        finally { Release(ref texture); Release(ref access); Release(ref surface); Close(frame); Release(ref frame); }
    }

    internal void SetCursorCapture(bool enabled)
    {
        if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("CAPTURE_THREAD");
        ObjectDisposedException.ThrowIf(session == 0, this);
        nint settings = Query(session, new("2c39ae40-7d2e-5044-804e-8b6799d4cf9e"));
        try { Check(((delegate* unmanaged[Stdcall]<nint, byte, int>)Slot(settings, 7))(settings, enabled ? (byte)1 : (byte)0)); }
        finally { Release(ref settings); }
    }

    public void Dispose()
    {
        if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("CAPTURE_THREAD");
        Close(session); Release(ref session); Close(pool); Release(ref pool); Release(ref item);
        Release(ref staging); Close(winrtDevice); Release(ref winrtDevice); Release(ref context); Release(ref device);
        if (initialized) { RoUninitialize(); initialized = false; }
    }
    private static void ValidateSize(int width, int height) { if (width < 1 || height < 1 || (long)width * height > 16_777_216) throw new InvalidDataException("CAPTURE_SIZE"); }
    private static nint Factory(string name, Guid iid)
    {
        Check(WindowsCreateString(name, (uint)name.Length, out nint str));
        try { Check(RoGetActivationFactory(str, in iid, out nint result)); return result; }
        finally { WindowsDeleteString(str); }
    }
    private static nint Query(nint obj, Guid iid) { nint result; Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(obj, 0))(obj, &iid, &result)); return result; }
    private static void Close(nint obj)
    {
        if (obj == 0) return;
        Guid iid = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e"); nint closable;
        if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(obj, 0))(obj, &iid, &closable) >= 0)
        { ((delegate* unmanaged[Stdcall]<nint, int>)Slot(closable, 6))(closable); Release(ref closable); }
    }
    private static nint Slot(nint obj, int index) => (*(nint**)obj)[index];
    private static void Release(ref nint obj) { if (obj == 0) return; nint old = obj; obj = 0; ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(old, 2))(old); }
    private static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
    [StructLayout(LayoutKind.Sequential)] private struct Size { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential)] private struct TextureDesc { public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccessFlags, MiscFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct Mapped { public nint Data; public uint RowPitch, DepthPitch; }
    [DllImport("combase.dll", ExactSpelling = true)] private static extern int RoInitialize(uint mode);
    [DllImport("combase.dll", ExactSpelling = true)] private static extern void RoUninitialize();
    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string value, uint length, out nint result);
    [DllImport("combase.dll", ExactSpelling = true)] private static extern int WindowsDeleteString(nint value);
    [DllImport("combase.dll", ExactSpelling = true)] private static extern int RoGetActivationFactory(nint name, in Guid iid, out nint result);
    [DllImport("d3d11.dll", ExactSpelling = true)] private static extern int D3D11CreateDevice(nint adapter, uint driverType, nint software, uint flags, nint levels, uint levelCount, uint sdkVersion, out nint device, out uint featureLevel, out nint context);
    [DllImport("d3d11.dll", ExactSpelling = true)] private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint device, out nint winrtDevice);
}
public sealed record Captured(int Width, int Height, long Timestamp, byte[] Pixels);
