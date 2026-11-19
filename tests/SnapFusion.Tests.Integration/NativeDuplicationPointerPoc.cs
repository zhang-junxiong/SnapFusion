using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

/// <summary>
/// Test-only public DXGI probe. It can copy only an explicitly supplied owned fixture ROI.
/// An invisible DXGI pointer is deliberately not interpreted as an invisible system cursor:
/// the driver may already have composed it into its desktop surface.
/// </summary>
internal sealed class NativeDuplicationPointerPoc : IDisposable
{
    private const int NotFound = unchecked((int)0x887A0002), WaitTimeout = unchecked((int)0x887A0027);
    private nint device, context, duplication, staging;
    private bool probedInitialShape;
    private int stageWidth, stageHeight;
    private readonly int owner = Environment.CurrentManagedThreadId;
    public int Left { get; private set; }
    public int Top { get; private set; }
    public int Rotation { get; private set; }

    public NativeDuplicationPointerPoc(nint monitor)
    {
        nint factory = 0, adapter = 0, output = 0, output1 = 0;
        try
        {
            Guid iid = new("770aae78-f26f-4dba-a829-253c83d1b387");
            Check(CreateDXGIFactory1(in iid, out factory));
            for (uint a = 0; a < 32; a++)
            {
                int result = Method<EnumObject>(factory, 12)(factory, a, out adapter);
                if (result == NotFound) break;
                Check(result);
                for (uint o = 0; o < 32; o++)
                {
                    result = Method<EnumObject>(adapter, 7)(adapter, o, out output);
                    if (result == NotFound) break;
                    Check(result);
                    Check(Method<GetOutputDescription>(output, 7)(output, out OutputDescription description));
                    if (description.Monitor == monitor)
                    {
                        Left = description.Left; Top = description.Top; Rotation = description.Rotation;
                        Check(D3D11CreateDevice(adapter, 0, 0, 0x20, 0, 0, 7, out device, out _, out context));
                        Guid outputIid = new("00cddea8-939b-4b83-a340-a685226666cc");
                        Check(Marshal.QueryInterface(output, in outputIid, out output1));
                        Check(Method<DuplicateOutput>(output1, 22)(output1, device, out duplication));
                        return;
                    }
                    Release(ref output);
                }
                Release(ref adapter);
            }
            throw new InvalidOperationException("The selected monitor has no DXGI output.");
        }
        catch { Dispose(); throw; }
        finally { Release(ref output1); Release(ref output); Release(ref adapter); Release(ref factory); }
    }

    public PointerUpdate? TryRead(PixelRect? ownedBounds = null)
    {
        if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Probe thread changed.");
        ObjectDisposedException.ThrowIf(duplication == 0, this);
        int result = Method<AcquireNextFrame>(duplication, 8)(duplication, 0, out FrameInformation info, out nint resource);
        if (result == WaitTimeout) return null;
        Check(result);
        try
        {
            PointerShape? shape = null;
            int? shapeResult = null; uint? shapeRequired = null;
            if (info.PointerShapeBufferSize != 0 || !probedInitialShape)
            {
                if (info.PointerShapeBufferSize > 1024 * 1024) throw new InvalidDataException("Pointer shape exceeds the probe's 1 MiB limit.");
                byte[] bytes = new byte[info.PointerShapeBufferSize == 0 ? 1024 * 1024 : info.PointerShapeBufferSize];
                GCHandle pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                try
                {
                    int hr = Method<GetFramePointerShape>(duplication, 11)(duplication, (uint)bytes.Length,
                        pinned.AddrOfPinnedObject(), out uint used, out ShapeInformation description);
                    shapeResult = hr; shapeRequired = used; probedInitialShape = true;
                    if (info.PointerShapeBufferSize != 0) Check(hr);
                    if (hr >= 0 && used != 0)
                    {
                        if (used > bytes.Length || description.Width > 4096 || description.Height > 8192 ||
                            description.Pitch > 32768 || (ulong)description.Pitch * description.Height > used)
                            throw new InvalidDataException("Invalid pointer shape dimensions.");
                        shape = new(description.Type, (int)description.Width, (int)description.Height, (int)description.Pitch,
                            description.HotX, description.HotY, Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, (int)used))), bytes[..(int)used]);
                    }
                }
                finally { pinned.Free(); CryptographicOperations.ZeroMemory(bytes); }
            }
            return new(info.LastPresentTime, info.LastMouseUpdateTime, info.AccumulatedFrames,
                info.PointerVisible != 0, info.PointerX + Left, info.PointerY + Top, shape, shapeResult, shapeRequired,
                ownedBounds is PixelRect bounds ? ReadOwnedRegion(resource, bounds) : null);
        }
        finally
        {
            Release(ref resource);
            Check(Method<ReleaseFrame>(duplication, 14)(duplication));
        }
    }

    public void Dispose()
    {
        if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Probe thread changed.");
        Release(ref staging); Release(ref duplication); Release(ref context); Release(ref device);
    }

    private byte[] ReadOwnedRegion(nint resource, PixelRect bounds)
    {
        if (Rotation != 1) throw new NotSupportedException("This diagnostic ROI reader requires an unrotated output.");
        nint texture = 0;
        try
        {
            Guid iid = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            Check(Marshal.QueryInterface(resource, in iid, out texture));
            Method<GetTextureDescription>(texture, 10)(texture, out TextureDescription source);
            int x = bounds.X - Left, y = bounds.Y - Top;
            if (x < 0 || y < 0 || bounds.IsEmpty || bounds.Width > 4096 || bounds.Height > 4096 ||
                (long)x + bounds.Width > source.Width || (long)y + bounds.Height > source.Height || source.Format != 87)
                throw new InvalidDataException("Invalid owned DXGI region.");
            if (stageWidth != bounds.Width || stageHeight != bounds.Height)
            {
                Release(ref staging);
                var description = new TextureDescription { Width = (uint)bounds.Width, Height = (uint)bounds.Height,
                    MipLevels = 1, ArraySize = 1, Format = 87, SampleCount = 1, Usage = 3, CpuAccessFlags = 0x20000 };
                Check(Method<CreateTexture>(device, 5)(device, ref description, 0, out staging));
                stageWidth = bounds.Width; stageHeight = bounds.Height;
            }
            var box = new SourceBox { Left = (uint)x, Top = (uint)y, Right = (uint)(x + bounds.Width),
                Bottom = (uint)(y + bounds.Height), Back = 1 };
            Method<CopyRegion>(context, 46)(context, staging, 0, 0, 0, 0, texture, 0, ref box);
            Check(Method<MapTexture>(context, 14)(context, staging, 0, 1, 0, out Mapped mapped));
            try
            {
                int stride = bounds.Width * 4;
                if (mapped.RowPitch < stride) throw new InvalidDataException("Invalid DXGI region pitch.");
                byte[] bytes = new byte[stride * bounds.Height];
                for (int row = 0; row < bounds.Height; row++)
                    Marshal.Copy(mapped.Data + checked(row * (int)mapped.RowPitch), bytes, row * stride, stride);
                return bytes;
            }
            finally { Method<UnmapTexture>(context, 15)(context, staging, 0); }
        }
        finally { Release(ref texture); }
    }

    private static T Method<T>(nint instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * nint.Size));
    private static void Release(ref nint value) { if (value != 0) { Marshal.Release(value); value = 0; } }
    private static void Check(int result) { if (result < 0) Marshal.ThrowExceptionForHR(result); }

    internal sealed record PointerUpdate(long PresentQpc, long PointerQpc, uint AccumulatedFrames,
        bool SeparatePointerVisible, int DesktopX, int DesktopY, PointerShape? Shape, int? ShapeProbeResult, uint? ShapeProbeRequired,
        [property: System.Text.Json.Serialization.JsonIgnore] byte[]? DesktopPixels);
    internal sealed record PointerShape(uint Type, int Width, int Height, int Pitch, int HotX, int HotY, string Hash,
        [property: System.Text.Json.Serialization.JsonIgnore] byte[] Bytes);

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
        public int RectsCoalesced, ProtectedContentMaskedOut;
        public int PointerX, PointerY, PointerVisible;
        public uint TotalMetadataBufferSize, PointerShapeBufferSize;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ShapeInformation
    { public uint Type, Width, Height, Pitch; public int HotX, HotY; }
    [StructLayout(LayoutKind.Sequential)] private struct TextureDescription
    { public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccessFlags, MiscFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct SourceBox { public uint Left, Top, Front, Right, Bottom, Back; }
    [StructLayout(LayoutKind.Sequential)] private struct Mapped { public nint Data; public uint RowPitch, DepthPitch; }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void GetTextureDescription(nint texture, out TextureDescription description);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateTexture(nint device, ref TextureDescription description, nint initial, out nint texture);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void CopyRegion(nint context, nint destination, uint subresource,
        uint x, uint y, uint z, nint source, uint sourceSubresource, ref SourceBox box);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int MapTexture(nint context, nint texture, uint subresource, uint type, uint flags, out Mapped mapped);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void UnmapTexture(nint context, nint texture, uint subresource);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int EnumObject(nint instance, uint index, out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetOutputDescription(nint instance, out OutputDescription description);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DuplicateOutput(nint instance, nint device, out nint duplication);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AcquireNextFrame(nint instance, uint timeout, out FrameInformation info, out nint resource);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetFramePointerShape(nint instance, uint capacity, nint buffer, out uint required, out ShapeInformation shape);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ReleaseFrame(nint instance);
    [DllImport("dxgi.dll", ExactSpelling = true)] private static extern int CreateDXGIFactory1(in Guid iid, out nint factory);
    [DllImport("d3d11.dll", ExactSpelling = true)] private static extern int D3D11CreateDevice(nint adapter, uint driverType,
        nint software, uint flags, nint levels, uint levelCount, uint sdkVersion, out nint device, out uint featureLevel, out nint context);
}
