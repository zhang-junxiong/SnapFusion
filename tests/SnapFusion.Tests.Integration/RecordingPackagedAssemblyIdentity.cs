using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using SnapFusion.Recording.Capture;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    private static void RecordPackagedCursorAssemblyIdentity(string evidence)
    {
        string? expectedPath = Environment.GetEnvironmentVariable("SNAPFUSION_PACKAGED_RECORDING_PATH");
        string? expectedHash = Environment.GetEnvironmentVariable("SNAPFUSION_PACKAGED_RECORDING_SHA256");
        if (expectedPath is null && expectedHash is null) return;
        Assembly assembly = typeof(WindowCursorCapture).Assembly;
        Assembly testAssembly = typeof(RecordingWorkerTests).Assembly;
        Type[] types = [typeof(WindowCursorCapture), typeof(WgcCapture), typeof(NativeCursorRaster), typeof(AnimatedCursorFrames)];
        static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        string location = Path.GetFullPath(assembly.Location), hash = Hash(location);
        var identities = types.Select(type => new
        {
            type = type.FullName, assemblyLocation = Path.GetFullPath(type.Assembly.Location),
            assemblySha256 = Hash(type.Assembly.Location), moduleVersionId = type.Assembly.ManifestModule.ModuleVersionId,
            sameAssembly = ReferenceEquals(assembly, type.Assembly)
        }).ToArray();
        var references = assembly.GetReferencedAssemblies().Select(reference => new { name = reference.Name, fullName = reference.FullName }).ToArray();
        bool passed = false; string? failure = null;
        try
        {
            Assert.False(string.IsNullOrWhiteSpace(expectedPath)); Assert.False(string.IsNullOrWhiteSpace(expectedHash));
            Assert.True(string.Equals(Path.GetFullPath(expectedPath!), location, StringComparison.OrdinalIgnoreCase),
                $"Recording assembly loaded from {location}, not the isolated package destination {expectedPath}.");
            Assert.True(string.Equals(expectedHash, hash, StringComparison.OrdinalIgnoreCase), "Loaded Recording assembly bytes differ from the candidate package.");
            Assert.All(identities, identity => Assert.True(identity.sameAssembly));
            // Recording currently has no non-framework managed dependency. Reject a newly
            // introduced dependency until the package harness explicitly copies its closure.
            Assert.All(references, reference => Assert.True(reference.name is "mscorlib" or "netstandard" or "Microsoft.CSharp" or "Microsoft.Win32.Primitives" ||
                reference.name?.StartsWith("System.", StringComparison.Ordinal) == true,
                $"Unmanifested Recording managed dependency: {reference.fullName}"));
            passed = true;
        }
        catch (Exception error) { failure = error.ToString(); throw; }
        finally
        {
            File.WriteAllText(Path.Combine(evidence, "loaded-assembly.json"), JsonSerializer.Serialize(new
            {
                passed, failure, processId = Environment.ProcessId, expectedPath, expectedSha256 = expectedHash,
                assemblyName = assembly.FullName, assemblyLocation = location, assemblySha256 = hash,
                moduleVersionId = assembly.ManifestModule.ModuleVersionId,
                loadContext = AssemblyLoadContext.GetLoadContext(assembly)?.Name, types = identities, referencedAssemblies = references,
                testAssemblyLocation = Path.GetFullPath(testAssembly.Location), testAssemblySha256 = Hash(testAssembly.Location),
                scope = "The four cursor implementation types are the actual loaded candidate Recording DLL in the isolated ANI test host; fixture and test framework remain the recorded test harness."
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
