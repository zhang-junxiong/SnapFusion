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
    [InlineData("hide")]
    [InlineData("minimize")]
    [InlineData("destroy")]
    public async Task NativeCandidatesClipNestedChildrenAndRejectUnavailableOwnedWindows(string change)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SnapFusion.Tests.Integration.exe"))
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("--owned-window-locator-fixture");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Owned native fixture did not start.");
        nint parent = 0;
        try
        {
            string? line = await process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);
            Assert.NotNull(line);
            using var json = JsonDocument.Parse(line);
            parent = (nint)json.RootElement.GetProperty("parent").GetInt64();
            nint child = (nint)json.RootElement.GetProperty("child").GetInt64(), nested = (nint)json.RootElement.GetProperty("nested").GetInt64();
            Assert.Equal(process.Id, json.RootElement.GetProperty("pid").GetInt32());
            var locator = new Win32WindowLocator(); var point = new PixelPoint(380, 280);
            var candidates = locator.FindCandidates(point);
            Assert.Equal(new PixelRect(370, 270, 130, 130), candidates.Single(x => x.Handle == nested).Bounds);
            Assert.Equal(new PixelRect(350, 250, 150, 150), candidates.Single(x => x.Handle == child).Bounds);
            Assert.Equal(new PixelRect(100, 100, 400, 300), candidates.Single(x => x.Handle == parent).Bounds);
            Assert.Equal(new[] { nested, child, parent }, candidates.Select(x => x.Handle));
            Assert.DoesNotContain(locator.FindCandidates(new PixelPoint(510, 280)), x => x.Handle == child || x.Handle == nested);
            if (change == "hide")
            {
                ShowWindow(child, 0);
                Assert.DoesNotContain(locator.FindCandidates(point), x => x.Handle == child || x.Handle == nested);
                ShowWindow(parent, 0); Assert.DoesNotContain(locator.FindCandidates(point), x => x.Handle == parent);
                ShowWindow(parent, 4); ShowWindow(child, 4);
                Assert.Contains(locator.FindCandidates(point), x => x.Handle == nested);
            }
            else if (change == "minimize")
            {
                ShowWindow(parent, 6); Assert.True(IsIconic(parent));
                Assert.DoesNotContain(locator.FindCandidates(point), x => x.Handle == parent || x.Handle == child || x.Handle == nested);
                ShowWindow(parent, 4); Assert.False(IsIconic(parent));
                Assert.Contains(locator.FindCandidates(point), x => x.Handle == nested);
            }
            else
            {
                Assert.True(PostMessage(child, 0x0010, 0, 0));
                await UntilAsync(() => !IsWindow(child) && !IsWindow(nested));
                Assert.Equal(parent, Assert.Single(locator.FindCandidates(point)).Handle);
                Assert.True(PostMessage(parent, 0x0010, 0, 0));
                await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.DoesNotContain(locator.FindCandidates(point), x => x.Handle == parent || x.Handle == child || x.Handle == nested);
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
    private static async Task UntilAsync(Func<bool> ready)
    {
        var timer = Stopwatch.StartNew();
        while (!ready()) { Assert.True(timer.Elapsed < TimeSpan.FromSeconds(3)); await Task.Delay(10, TestContext.Current.CancellationToken); }
    }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
}
