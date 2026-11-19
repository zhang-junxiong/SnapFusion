using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace SnapFusion.Recording.Capture;

public sealed class DesktopCaptureException(string code, int nativeHResult = 0, Exception? inner = null) : Exception(code, inner)
{
    public string Code { get; } = code;
    public int NativeHResult { get; } = nativeHResult;
}

/// <summary>
/// A single physical monitor region, with the pointer from the same DXGI frame.
/// Embedded cursors stay in the desktop pixels; only a visible separate pointer plane is drawn.
/// Native ownership is confined to the recording worker's actor thread. No input is synthesized.
/// </summary>
[SupportedOSPlatform("windows10.0.19041")]
public sealed class DesktopRegionCapture : IRecordingCapture
{
    private const int NotFound = unchecked((int)0x887A0002), WaitTimeout = unchecked((int)0x887A0027);
    private nint device, context, duplication, staging;
    private readonly int owner = Environment.CurrentManagedThreadId;
    private readonly int regionLeft, regionTop;
    private int desktopLeft, desktopTop, desktopWidth, desktopHeight;
    private DesktopRotation rotation;
    private DesktopSourceBounds sourceBounds;
    private bool pointerVisible;
    private int pointerX, pointerY;
    private ShapeInformation pointerShape;
    private byte[]? pointerPixels;
    private readonly DesktopImageCache desktopImage = new();
    private readonly bool collectDiagnostics;
    internal DesktopFrameDiagnostic? LastFrameDiagnostic { get; private set; }
    public int Width { get; }
    public int Height { get; }

    public DesktopRegionCapture(nint monitor, int left, int top, int width, int height)
        : this(monitor, left, top, width, height, collectDiagnostics: false) { }

    // Native observations are opt-in for integration diagnostics and do not select or suppress frames.
    internal DesktopRegionCapture(nint monitor, int left, int top, int width, int height, bool collectDiagnostics)
    {
        if (monitor == 0 || width < 1 || height < 1 || (long)width * height > 16_777_216)
            throw new ArgumentException("Invalid desktop capture region.");
        regionLeft = left; regionTop = top; Width = width; Height = height; this.collectDiagnostics = collectDiagnostics;
        nint factory = 0, adapter = 0, output = 0, output1 = 0;
        try
        {
            Guid iid = new("770aae78-f26f-4dba-a829-253c83d1b387");
            Check(CreateDXGIFactory1(in iid, out factory), starting: true);
            for (uint a = 0; ; a++)
            {
                int result = Method<EnumObject>(factory, 12)(factory, a, out adapter);
                if (result == NotFound) break;
                Check(result, starting: true);
                for (uint o = 0; ; o++)
                {
                    result = Method<EnumObject>(adapter, 7)(adapter, o, out output);
                    if (result == NotFound) break;
                    Check(result, starting: true);
                    Check(Method<GetOutputDescription>(output, 7)(output, out OutputDescription description), starting: true);
                    if (description.Monitor == monitor && description.AttachedToDesktop != 0)
                    {
                        desktopLeft = description.Left; desktopTop = description.Top;
                        desktopWidth = checked(description.Right - description.Left); desktopHeight = checked(description.Bottom - description.Top);
                        rotation = description.Rotation == 0 ? DesktopRotation.Identity : (DesktopRotation)description.Rotation;
                        sourceBounds = DesktopFrameGeometry.SourceBounds(desktopWidth, desktopHeight,
                            checked(left - desktopLeft), checked(top - desktopTop), width, height, rotation);
                        // The D3D device must belong to this output's adapter, including secondary GPUs.
                        Check(D3D11CreateDevice(adapter, 0, 0, 0x20, 0, 0, 7, out device, out _, out context), starting: true);
                        Guid outputIid = new("00cddea8-939b-4b83-a340-a685226666cc");
                        Check(Marshal.QueryInterface(output, in outputIid, out output1), starting: true);
                        Check(Method<DuplicateOutput>(output1, 22)(output1, device, out duplication), starting: true);
                        return;
                    }
                    Release(ref output);
                }
                Release(ref adapter);
            }
            throw new DesktopCaptureException("CURSOR_CAPTURE_UNAVAILABLE");
        }
        catch (Exception error)
        {
            Dispose();
            if (error is OutOfMemoryException or DesktopCaptureException) throw;
            throw new DesktopCaptureException("CURSOR_CAPTURE_UNAVAILABLE", error.HResult, error);
        }
        finally { Release(ref output1); Release(ref output); Release(ref adapter); Release(ref factory); }
    }

    public Captured? TryRead() => TryRead(CancellationToken.None);

    public Captured? TryRead(CancellationToken cancellationToken)
    {
        EnsureOwner(); ObjectDisposedException.ThrowIf(duplication == 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        // No native frame wait can hold up the worker's pause/stop command processing.
        int result = Method<AcquireNextFrame>(duplication, 8)(duplication, 0, out FrameInformation info, out nint resource);
        if (result == WaitTimeout) return null;
        Check(result);
        if (collectDiagnostics)
            LastFrameDiagnostic = new(Stopwatch.GetTimestamp(), info.LastPresentTime, info.LastMouseUpdateTime,
                info.AccumulatedFrames, info.PointerVisible != 0, info.PointerX, info.PointerY,
                info.PointerShapeBufferSize, info.TotalMetadataBufferSize, info.ProtectedContentMaskedOut != 0,
                pointerVisible, pointerPixels?.Length ?? 0, pointerShape.Type, (int)rotation);
        byte[]? pixels = null;
        Captured? captured = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (info.LastMouseUpdateTime != 0)
            {
                pointerVisible = info.PointerVisible != 0;
                // DXGI leaves Position undefined while the separate pointer is invisible.
                if (pointerVisible)
                {
                    pointerX = checked(info.PointerX + desktopLeft); pointerY = checked(info.PointerY + desktopTop);
                }
            }
            if (info.PointerShapeBufferSize != 0 || pointerVisible && pointerPixels is null)
                ReadPointerShape(info.PointerShapeBufferSize);
            if (collectDiagnostics && LastFrameDiagnostic is DesktopFrameDiagnostic observed)
                LastFrameDiagnostic = observed with { ComposedSeparatePointer = pointerVisible,
                    CachedShapeBytes = pointerPixels?.Length ?? 0, CachedShapeType = pointerShape.Type };
            pixels = desktopImage.ReadFrame(info.LastPresentTime, () => ReadRegion(resource, cancellationToken), cancellationToken);
            if (pixels is null) return null; // Keep pointer metadata until the first real desktop update.
            if (pointerVisible)
            {
                if (pointerPixels is null) throw new DesktopCaptureException("CURSOR_CAPTURE_LOST");
                DesktopPointerCompositor.Composite(pixels, Width, Height, checked(Width * 4), (DesktopPointerShapeType)pointerShape.Type,
                    (int)pointerShape.Width, (int)pointerShape.Height, (int)pointerShape.Pitch, pointerPixels,
                    checked(pointerX - regionLeft), checked(pointerY - regionTop), cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            long qpc = Math.Max(info.LastPresentTime, info.LastMouseUpdateTime);
            long timestamp = (long)((decimal)(qpc > 0 ? qpc : Stopwatch.GetTimestamp()) * TimeSpan.TicksPerSecond / Stopwatch.Frequency);
            captured = new Captured(Width, Height, timestamp, pixels); pixels = null;
            return captured;
        }
        catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException or DesktopCaptureException))
        { throw new DesktopCaptureException("CURSOR_CAPTURE_LOST", error.HResult, error); }
        finally
        {
            if (pixels is not null) CryptographicOperations.ZeroMemory(pixels);
            Release(ref resource);
            int released = Method<ReleaseFrame>(duplication, 14)(duplication);
            if (released < 0 && captured is not null) CryptographicOperations.ZeroMemory(captured.Pixels);
            Check(released);
        }
    }

    private void ReadPointerShape(uint requested)
    {
        if (requested > DesktopPointerCompositor.MaximumShapeBytes) throw new DesktopCaptureException("CURSOR_CAPTURE_LOST");
        byte[] bytes = new byte[requested == 0 ? DesktopPointerCompositor.MaximumShapeBytes : requested];
        GCHandle pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            Check(Method<GetFramePointerShape>(duplication, 11)(duplication, (uint)bytes.Length, pin.AddrOfPinnedObject(),
                out uint used, out ShapeInformation shape));
            if (used == 0 || used > bytes.Length) throw new DesktopCaptureException("CURSOR_CAPTURE_LOST");
            DesktopPointerCompositor.Validate((DesktopPointerShapeType)shape.Type, checked((int)shape.Width),
                checked((int)shape.Height), checked((int)shape.Pitch), bytes.AsSpan(0, (int)used));
            byte[] replacement = bytes[..(int)used];
            if (pointerPixels is not null) CryptographicOperations.ZeroMemory(pointerPixels);
            pointerPixels = replacement; pointerShape = shape;
        }
        finally { pin.Free(); CryptographicOperations.ZeroMemory(bytes); }
    }

    private unsafe byte[] ReadRegion(nint resource, CancellationToken cancellationToken)
    {
        nint texture = 0;
        try
        {
            Guid iid = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            Check(Marshal.QueryInterface(resource, in iid, out texture));
            Method<GetTextureDescription>(texture, 10)(texture, out TextureDescription source);
            bool swapped = rotation is DesktopRotation.Rotate90 or DesktopRotation.Rotate270;
            if (source.Width != (swapped ? desktopHeight : desktopWidth) || source.Height != (swapped ? desktopWidth : desktopHeight) ||
                source.Format != 87 || source.SampleCount != 1) throw new DesktopCaptureException("CURSOR_CAPTURE_LOST");
            if (staging == 0)
            {
                var description = new TextureDescription { Width = (uint)sourceBounds.Width, Height = (uint)sourceBounds.Height,
                    MipLevels = 1, ArraySize = 1, Format = 87, SampleCount = 1, Usage = 3, CpuAccessFlags = 0x20000 };
                Check(Method<CreateTexture>(device, 5)(device, ref description, 0, out staging));
            }
            // The CPU receives only the selected region; adjacent applications never enter managed memory.
            var box = new SourceBox { Left = (uint)sourceBounds.Left, Top = (uint)sourceBounds.Top,
                Right = (uint)(sourceBounds.Left + sourceBounds.Width), Bottom = (uint)(sourceBounds.Top + sourceBounds.Height), Back = 1 };
            Method<CopyRegion>(context, 46)(context, staging, 0, 0, 0, 0, texture, 0, ref box);
            Check(Method<MapTexture>(context, 14)(context, staging, 0, 1, 0, out Mapped mapped));
            byte[]? pixels = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (mapped.RowPitch < (long)sourceBounds.Width * 4 || (mapped.RowPitch & 3) != 0 ||
                    (long)mapped.RowPitch * sourceBounds.Height > 128 * 1024 * 1024)
                    throw new DesktopCaptureException("CURSOR_CAPTURE_LOST");
                pixels = new byte[checked(Width * Height * 4)];
                var data = new ReadOnlySpan<byte>((void*)mapped.Data, checked((int)mapped.RowPitch * sourceBounds.Height));
                DesktopFrameGeometry.CopyRotated(data, sourceBounds.Width, sourceBounds.Height, (int)mapped.RowPitch,
                    pixels, Width, Height, rotation, cancellationToken);
                // The desktop is opaque; the unused surface alpha byte must not leak into PNG output.
                for (int y = 0; y < Height; y++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    for (int x = 0; x < Width; x++) pixels[(y * Width + x) * 4 + 3] = 255;
                }
                byte[] completed = pixels; pixels = null; return completed;
            }
            finally
            {
                if (pixels is not null) CryptographicOperations.ZeroMemory(pixels);
                Method<UnmapTexture>(context, 15)(context, staging, 0);
            }
        }
        finally { Release(ref texture); }
    }

    public void Dispose()
    {
        EnsureOwner();
        if (pointerPixels is not null) CryptographicOperations.ZeroMemory(pointerPixels); pointerPixels = null;
        desktopImage.Dispose();
        Release(ref staging); Release(ref duplication); Release(ref context); Release(ref device);
    }

    private void EnsureOwner() { if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("CAPTURE_THREAD"); }
    private static T Method<T>(nint instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * nint.Size));
    private static void Release(ref nint value) { if (value != 0) { Marshal.Release(value); value = 0; } }
    private static void Check(int result, bool starting = false)
    { if (result < 0) throw new DesktopCaptureException(starting ? "CURSOR_CAPTURE_UNAVAILABLE" : "CURSOR_CAPTURE_LOST", result); }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct OutputDescription
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public int Left, Top, Right, Bottom, AttachedToDesktop, Rotation;
        public nint Monitor;
    }
    [StructLayout(LayoutKind.Sequential)] private struct FrameInformation
    {
        public long LastPresentTime, LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced, ProtectedContentMaskedOut, PointerX, PointerY, PointerVisible;
        public uint TotalMetadataBufferSize, PointerShapeBufferSize;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ShapeInformation
    { public uint Type, Width, Height, Pitch; public int HotX, HotY; }
    [StructLayout(LayoutKind.Sequential)] private struct TextureDescription
    { public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccessFlags, MiscFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct SourceBox { public uint Left, Top, Front, Right, Bottom, Back; }
    [StructLayout(LayoutKind.Sequential)] private struct Mapped { public nint Data; public uint RowPitch, DepthPitch; }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int EnumObject(nint instance, uint index, out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetOutputDescription(nint instance, out OutputDescription description);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DuplicateOutput(nint instance, nint device, out nint duplication);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AcquireNextFrame(nint instance, uint timeout, out FrameInformation info, out nint resource);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetFramePointerShape(nint instance, uint capacity, nint buffer, out uint required, out ShapeInformation shape);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ReleaseFrame(nint instance);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void GetTextureDescription(nint texture, out TextureDescription description);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateTexture(nint device, ref TextureDescription description, nint initial, out nint texture);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void CopyRegion(nint context, nint destination, uint subresource,
        uint x, uint y, uint z, nint source, uint sourceSubresource, ref SourceBox box);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int MapTexture(nint context, nint texture, uint subresource, uint type, uint flags, out Mapped mapped);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void UnmapTexture(nint context, nint texture, uint subresource);
    [DllImport("dxgi.dll", ExactSpelling = true)] private static extern int CreateDXGIFactory1(in Guid iid, out nint factory);
    [DllImport("d3d11.dll", ExactSpelling = true)] private static extern int D3D11CreateDevice(nint adapter, uint driverType,
        nint software, uint flags, nint levels, uint levelCount, uint sdkVersion, out nint device, out uint featureLevel, out nint context);
}

internal readonly record struct DesktopFrameDiagnostic(long AcquiredQpc, long LastPresentQpc, long LastMouseUpdateQpc,
    uint AccumulatedFrames, bool RawSeparatePointerVisible, int RawPointerX, int RawPointerY,
    uint PointerShapeBufferSize, uint TotalMetadataBufferSize, bool ProtectedContentMaskedOut,
    bool ComposedSeparatePointer, int CachedShapeBytes, uint CachedShapeType, int Rotation);

