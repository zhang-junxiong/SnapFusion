using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SnapFusion.Tests.Integration;

// Read-only Restart Manager queries for our test files. Never shuts down or restarts an owner.
internal static class RecordingLeaseDiagnostics
{
    internal sealed record Result(uint Error, uint[] Owners);
    internal static Result Query(string file)
    {
        uint error = RmStartSession(out uint session, 0, new StringBuilder(33));
        if (error != 0) return new(error, []);
        try
        {
            error = RmRegisterResources(session, 1, [Path.GetFullPath(file)], 0, 0, 0, 0);
            if (error != 0) return new(error, []);
            uint count = 0;
            error = RmGetList(session, out uint needed, ref count, null, out _);
            for (int attempt = 0; error == 234 && needed is > 0 and <= 64 && attempt < 2; attempt++)
            {
                var owners = new OwnerInfo[needed]; count = needed;
                error = RmGetList(session, out needed, ref count, owners, out _);
                if (error == 0) return new(0, owners.Take((int)count).Select(x => x.Process.Id).ToArray());
            }
            return new(error, []);
        }
        finally { RmEndSession(session); }
    }
    internal static void Log(string directory, string stage, Exception failure)
    {
        TestContext.Current.TestOutputHelper?.WriteLine($"{stage}: {failure}");
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, ".lease", SearchOption.AllDirectories).Take(8))
            {
                Result result = Query(file);
                TestContext.Current.TestOutputHelper?.WriteLine($"lease-query stage={stage};error={result.Error};ownerPids={string.Join(',', result.Owners)}");
            }
        }
        catch (Exception error) { TestContext.Current.TestOutputHelper?.WriteLine($"lease-query-failed={error.GetType().Name};hresult={error.HResult:X8}"); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessIdentity { public uint Id; public System.Runtime.InteropServices.ComTypes.FILETIME Start; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct OwnerInfo
    {
        public ProcessIdentity Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceName;
        public int AppType; public uint AppStatus, SessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint RmStartSession(out uint session, uint flags, StringBuilder key);
    [DllImport("rstrtmgr.dll", ExactSpelling = true)] private static extern uint RmEndSession(uint session);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint RmRegisterResources(uint session, uint fileCount,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] files, uint appCount, nint applications, uint serviceCount, nint services);
    [DllImport("rstrtmgr.dll", ExactSpelling = true)] private static extern uint RmGetList(uint session, out uint needed, ref uint count, [In, Out] OwnerInfo[]? owners, out uint reasons);
}

public sealed partial class RecordingWorkerTests
{
    [Fact]
    public void LeaseDiagnosticsIdentifiesOwnedLockWithoutReleasingIt()
    {
        using var directory = new TestDirectory(); string path = Path.Combine(directory.Path, ".lease");
        using var held = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        var result = RecordingLeaseDiagnostics.Query(path);
        Assert.Equal(0u, result.Error); Assert.Contains((uint)Environment.ProcessId, result.Owners);
        Assert.Throws<IOException>(() => { using var second = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); });
    }
}
