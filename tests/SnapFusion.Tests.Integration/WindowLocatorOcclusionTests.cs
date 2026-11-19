using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed partial class WindowLocatorLifecycleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeCandidatesFollowVisibleSiblingBranchAndRestoreAfterZOrderChanges(bool rtl)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SnapFusion.Tests.Integration.exe"))
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("--owned-window-locator-fixture"); start.ArgumentList.Add("--overlap");
        if (rtl) start.ArgumentList.Add("--rtl");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Owned native fixture did not start.");
        nint parent = 0;
        try
        {
            string? line = await process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);
            Assert.NotNull(line); using var json = JsonDocument.Parse(line);
            parent = Handle("parent"); nint child = Handle("child"), nested = Handle("nested"), front = Handle("front"), frontNested = Handle("frontNested");
            Assert.Equal(process.Id, json.RootElement.GetProperty("pid").GetInt32());
            Assert.True(OcclusionGetWindowRect(frontNested, out var bounds));
            var point = new PixelPoint((bounds.Left + bounds.Right) / 2, (bounds.Top + bounds.Bottom) / 2);
            var locator = new Win32WindowLocator();
            AssertBranch(frontNested, front, parent);
            // Disabled controls are still visible and must not expose a sibling hidden behind them.
            OcclusionEnableWindow(front, false); AssertBranch(frontNested, front, parent);
            OcclusionEnableWindow(front, true);
            ShowWindow(front, 0); AssertBranch(nested, child, parent);
            ShowWindow(front, 4); AssertBranch(frontNested, front, parent);
            Assert.True(OcclusionSetWindowPos(front, 1, 0, 0, 0, 0, 0x13)); AssertBranch(nested, child, parent);
            Assert.True(OcclusionSetWindowPos(front, 0, 0, 0, 0, 0, 0x13)); AssertBranch(frontNested, front, parent);
            Assert.True(PostMessage(front, 0x0010, 0, 0)); await UntilAsync(() => !IsWindow(front));
            AssertBranch(nested, child, parent);
            ShowWindow(parent, 0);
            Assert.DoesNotContain(locator.FindCandidates(point), x => x.Handle == parent || x.Handle == child || x.Handle == nested);
            TestContext.Current.TestOutputHelper!.WriteLine($"rtl={rtl};point={point.X},{point.Y};visibleBranch=front;disabled=front;hidden=back;lowered=back;raised=front;destroyed=back;hiddenRoot=excluded");
            nint Handle(string name) => (nint)json.RootElement.GetProperty(name).GetInt64();
            void AssertBranch(params nint[] expected)
            {
                var actual = locator.FindCandidates(point);
                Assert.Equal(expected, actual.Select(x => x.Handle));
                Assert.All(actual, candidate => Assert.True(candidate.Bounds.Contains(point)));
            }
        }
        finally
        {
            if (parent != 0 && IsWindow(parent)) PostMessage(parent, 0x0010, 0, 0);
            try { await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken); }
            finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(TestContext.Current.CancellationToken); } }
        }
        Assert.Equal(0, process.ExitCode);
    }
    [StructLayout(LayoutKind.Sequential)] private struct OcclusionRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool OcclusionGetWindowRect(nint hwnd, out OcclusionRect rectangle);
    [DllImport("user32.dll", EntryPoint = "SetWindowPos", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool OcclusionSetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "EnableWindow")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool OcclusionEnableWindow(nint hwnd, bool enabled);
}
