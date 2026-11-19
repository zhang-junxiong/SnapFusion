using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace SnapFusion.Recording.Capture;

/// <summary>Owns validated static ANI steps; an unavailable optional probe fails closed.</summary>
internal sealed class AnimatedCursorFrames : IDisposable
{
    internal const long MaximumPixelBytes = 16 * 1024 * 1024;
    private readonly List<Frame> frames = [];
    private long shapeBytes, largestFrameBytes;
    internal int Count => frames.Count;
    internal bool RequiresSoftwareComposition { get; private set; }
    internal long PixelBytes => 4 * shapeBytes;
    internal long PeakPixelBytes => PixelBytes + 4 * largestFrameBytes;
    internal Frame this[uint step] => frames[checked((int)step)];

    internal static AnimatedCursorFrames Create(nint cursor, NativeCursorRaster original)
    {
        var result = new AnimatedCursorFrames(); nint module = 0;
        try
        {
            if (!original.IsAnimated || original.FrameCount is < 2 or > 255 || !NativeLibrary.TryLoad(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "user32.dll"), out module) ||
                !NativeLibrary.TryGetExport(module, "GetCursorFrameInfo", out nint address)) throw Unavailable();
            var getFrame = Marshal.GetDelegateForFunctionPointer<GetFrame>(address);
            var deadline = Stopwatch.StartNew(); var geometryByImage = new Dictionary<string, (int X, int Y)>();
            var canonicalByImage = new Dictionary<string, uint>();
            for (uint step = 0; step < original.FrameCount; step++)
            {
                if (deadline.Elapsed > TimeSpan.FromMilliseconds(200)) throw Unavailable();
                nint child = getFrame(cursor, 0, step, out _, out uint count);
                if (child == 0 || child == cursor || count != original.FrameCount || count > 255) throw Unavailable();
                var descriptor = NativeCursorRaster.Describe(child);
                long bytes = checked((long)descriptor.Width * descriptor.Height * 4);
                // Account for owned bitmap/mask, raster DIB, cleared buffer and validation scratch.
                long largest = Math.Max(result.largestFrameBytes, bytes);
                long sourceRasterBytes = checked(2L * original.Width * original.Height * 4);
                if (4 * (result.shapeBytes + bytes) + 4 * largest + sourceRasterBytes > MaximumPixelBytes) throw Unavailable();
                // The API returns a borrowed static child. Copy only that child, never the ANI.
                nint copy = CopyIcon(child); if (copy == 0 || copy == child || copy == cursor) throw Unavailable();
                NativeCursorRaster? raster = null;
                try
                {
                    raster = new NativeCursorRaster(copy);
                    if (raster.IsAnimated || (raster.Width, raster.Height, raster.HotX, raster.HotY, raster.IsAnimated) != descriptor) throw Unavailable();
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    byte[] background = new byte[checked((int)bytes)];
                    try
                    {
                        for (int pass = 0; pass < 2; pass++)
                        {
                            Array.Fill(background, pass == 0 ? (byte)0 : (byte)255);
                            for (int p = 3; p < background.Length; p += 4) background[p] = 255;
                            byte[]? reference = null, actual = null;
                            try
                            {
                                reference = raster.RenderResource(cursor, background, raster.Width, raster.Height, step);
                                actual = raster.Render(background, raster.Width, raster.Height, 0, 0, 0);
                                if (!reference.AsSpan().SequenceEqual(actual)) throw Unavailable();
                                hash.AppendData(actual);
                            }
                            finally { if (reference is not null) CryptographicOperations.ZeroMemory(reference); if (actual is not null) CryptographicOperations.ZeroMemory(actual); }
                        }
                    }
                    finally { CryptographicOperations.ZeroMemory(background); }
                    string image = $"{raster.Width}x{raster.Height}:" + Convert.ToHexString(hash.GetHashAndReset());
                    var hotspot = (raster.HotX, raster.HotY);
                    // An identical image at different hotspots cannot be distinguished from
                    // the native stream's known image/geometry race. Never guess its step.
                    if (geometryByImage.TryGetValue(image, out var known) && known != hotspot) throw Unavailable();
                    geometryByImage[image] = hotspot;
                    if (!canonicalByImage.TryGetValue(image, out uint canonical)) canonicalByImage[image] = canonical = step;
                    result.frames.Add(new Frame(copy, raster, canonical)); copy = 0; raster = null;
                    result.shapeBytes += bytes; result.largestFrameBytes = largest;
                }
                finally { raster?.Dispose(); if (copy != 0 && copy != child && copy != cursor) DestroyCursor(copy); }
            }
            GC.KeepAlive(getFrame);
            if (deadline.Elapsed > TimeSpan.FromMilliseconds(200)) throw Unavailable();
            Frame first = result.frames[0];
            result.RequiresSoftwareComposition = result.frames.Any(frame => frame.Raster.Width != first.Raster.Width || frame.Raster.Height != first.Raster.Height ||
                frame.Raster.HotX != first.Raster.HotX || frame.Raster.HotY != first.Raster.HotY);
            return result;
        }
        catch { result.Dispose(); throw; }
        finally { if (module != 0) NativeLibrary.Free(module); }
    }

    public void Dispose() { foreach (Frame frame in frames) frame.Dispose(); frames.Clear(); shapeBytes = largestFrameBytes = 0; }
    private static DesktopCaptureException Unavailable() => new("CURSOR_CAPTURE_UNAVAILABLE");
    internal sealed class Frame(nint cursor, NativeCursorRaster raster, uint canonicalStep) : IDisposable
    {
        private nint ownedCursor = cursor;
        internal NativeCursorRaster Raster { get; } = raster;
        internal uint CanonicalStep { get; } = canonicalStep;
        public void Dispose() { Raster.Dispose(); if (ownedCursor != 0) DestroyCursor(ownedCursor); ownedCursor = 0; }
    }
    // ABI declaration: Wine's Windows cursoricon conformance tests, GetCursorFrameInfo.
    // Microsoft does not publish a compatibility contract; loading and results are optional.
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint GetFrame(nint cursor, uint reserved, uint step, out uint rate, out uint steps);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint CopyIcon(nint cursor);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool DestroyCursor(nint cursor);
}
