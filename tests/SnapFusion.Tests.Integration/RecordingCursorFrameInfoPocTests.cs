using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using SnapFusion.Recording.Capture;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    [Trait("Category", "NativeCursorMetadataPoc")]
    public void UndocumentedCursorFrameMetadataCanDescribeOnlyOwnedAnimationResources()
    {
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_CURSOR_FRAMEINFO_POC");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(evidence), "Explicit undocumented API experiment; never a product dependency or compatibility acceptance.");
        const string declarationSource = "https://github.com/wine-mirror/wine/blob/master/dlls/user32/tests/cursoricon.c#L1620";
        // The ABI is declared by Wine's Windows conformance tests. This is not a Microsoft API contract.
        nint library = NativeLibrary.Load(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "user32.dll"));
        var observations = new List<object>(); string? failure = null; string stage = "export";
        try
        {
            Assert.True(NativeLibrary.TryGetExport(library, "GetCursorFrameInfo", out nint address));
            var getFrame = Marshal.GetDelegateForFunctionPointer<GeometryGetFrame>(address);
            foreach (bool differentDimensions in new[] { false, true })
            {
                using var directory = new TestDirectory(); string path = Path.Combine(directory.Path, "owned.ani");
                var geometry = differentDimensions ? new[] { (24, 16, 2, 3), (64, 48, 2, 3) } : new[] { (32, 32, 2, 3), (32, 32, 21, 17) };
                File.WriteAllBytes(path, CreateTwoFrameCursor(geometry: geometry, opaqueEdges: true));
                // LR_LOADFROMFILE without LR_SHARED makes the parent cursor unambiguously test-owned.
                nint parent = GeometryLoadImage(0, path, 2, 0, 0, 0x10 | 0x40); Assert.NotEqual(0, parent);
                var children = new List<nint>(); var copies = new List<nint>(); var hashes = new List<string>();
                byte[] background = SolidRecordingBackground(); stage = differentDimensions ? "sizes" : "hotspots";
                try
                {
                    using (var original = new NativeCursorRaster(parent))
                    {
                        Assert.Equal(2, original.FrameCount);
                        for (uint step = 0; step < 2; step++)
                        {
                            nint child = getFrame(parent, 0, step, out uint rate, out uint steps); Assert.NotEqual(0, child);
                            Assert.NotEqual(parent, child); Assert.Equal(6u, rate); Assert.Equal(2u, steps); children.Add(child);
                            nint again = getFrame(parent, 0, step, out uint repeatedRate, out uint repeatedSteps);
                            Assert.Equal(child, again); Assert.Equal(rate, repeatedRate); Assert.Equal(steps, repeatedSteps);
                            using var resource = new NativeCursorRaster(child);
                            observations.Add(new { stage, step, parent = parent.ToInt64(), child = child.ToInt64(), rate, steps,
                                resource.Width, resource.Height, resource.HotX, resource.HotY, resource.FrameCount, operation = "metadata" });
                            Assert.Equal(1, resource.FrameCount);
                            var raw = geometry[step]; Assert.Equal(raw.Item3 * resource.Width / raw.Item1, resource.HotX);
                            Assert.Equal(raw.Item4 * resource.Height / raw.Item2, resource.HotY);
                            byte[] expected = original.Render(background, 320, 200, 100, 80, step);
                            byte[] actual = resource.Render(background, 320, 200, 100, 80, 0);
                            try
                            {
                                Assert.Equal(expected, actual); string hash = Convert.ToHexString(SHA256.HashData(actual)); hashes.Add(hash);
                                nint copy = RasterCopyIcon(child); Assert.NotEqual(0, copy); Assert.NotEqual(child, copy); copies.Add(copy);
                                observations.Add(new { stage, step, parent = parent.ToInt64(), child = child.ToInt64(), copy = copy.ToInt64(), rate, steps,
                                    resource.Width, resource.Height, resource.HotX, resource.HotY, hash });
                            }
                            finally { CryptographicOperations.ZeroMemory(expected); CryptographicOperations.ZeroMemory(actual); }
                        }
                        Assert.NotEqual(hashes[0], hashes[1]); Assert.Equal(0, getFrame(parent, 0, 2, out _, out _));
                    }
                    Assert.True(RasterDestroyCursor(parent)); parent = 0;
                    for (int step = 0; step < children.Count; step++)
                    {
                        var info = new GeometryIconInfoEx { Size = (uint)Marshal.SizeOf<GeometryIconInfoEx>(), Module = "", Resource = "" };
                        bool childStillValid = GeometryGetIconInfoEx(children[step], ref info);
                        if (info.Mask != 0) RasterDeleteObject(info.Mask); if (info.Color != 0) RasterDeleteObject(info.Color);
                        using var ownedCopy = new NativeCursorRaster(copies[step]); byte[] after = ownedCopy.Render(background, 320, 200, 100, 80, 0);
                        try
                        {
                            string afterHash = Convert.ToHexString(SHA256.HashData(after)); Assert.Equal(hashes[step], afterHash);
                            observations.Add(new { stage, step, parentDestroyed = true, childStillValid, ownedCopyStillValid = true, afterHash });
                        }
                        finally { CryptographicOperations.ZeroMemory(after); }
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(background); if (parent != 0) RasterDestroyCursor(parent);
                    // Child handles are borrowed from the ANI; only copies and parent are owned.
                    foreach (nint copy in copies) RasterDestroyCursor(copy);
                }
            }
            stage = "passed";
        }
        catch (Exception error) { failure = error.ToString(); throw; }
        finally
        {
            NativeLibrary.Free(library); Directory.CreateDirectory(evidence!);
            File.WriteAllText(Path.Combine(evidence!, "frameinfo.json"), JsonSerializer.Serialize(new { declarationSource,
                platform = Environment.OSVersion.VersionString, architecture = RuntimeInformation.ProcessArchitecture.ToString(), stage, failure, observations }));
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint GeometryGetFrame(nint cursor, uint reserved, uint step, out uint rate, out uint steps);
    [DllImport("user32.dll", EntryPoint = "LoadImageW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint GeometryLoadImage(nint module, string name, uint type, int width, int height, uint flags);
}
