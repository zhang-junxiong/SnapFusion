using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

/// <summary>G06B: a real Edge page with a fixed header, high-texture rows, dynamic rows and scrollY ground truth.</summary>
public sealed class ScrollBrowserTests
{
    /// <summary>
    /// Owned Edge window + local page. The page reports its real scrollY in the window title (ground truth),
    /// rows carry unique colors plus vertical gridlines so pixel overlap is distinctive. Frames are captured
    /// only after the reported scrollY settles; every step saves its frame, title and stitcher verdict.
    /// The physical pointer is never moved and the user's default browser profile is not used.
    /// </summary>
    [Fact]
    public Task RealEdgeFixedHeaderDistinctiveTextureAndDynamicContentStitchOrReport() => OnSta(async () =>
    {
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_G06B_BROWSER_EVIDENCE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(evidence),
            "Opt-in real Edge long-scroll diagnostic: set SNAPFUSION_G06B_BROWSER_EVIDENCE; only an owned profile and a local page are used.");
        string edge = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft", "Edge", "Application", "msedge.exe");
        if (!File.Exists(edge)) Assert.Skip("Microsoft Edge is not installed in this environment.");
        string root = Path.Combine(Path.GetTempPath(), "SnapFusionBrowserScroll", Guid.NewGuid().ToString("N"));
        string profile = Path.Combine(root, "profile"), page = Path.Combine(root, "fixture.html");
        Directory.CreateDirectory(profile); Directory.CreateDirectory(evidence!);
        string fixtureTitle = "SnapFusion Scroll Browser Fixture " + Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(page, Html.Replace("SnapFusion Scroll Browser Fixture", fixtureTitle, StringComparison.Ordinal), new UTF8Encoding(false));
        var start = new ProcessStartInfo(edge) { UseShellExecute = false };
        foreach (string argument in new[]
        {
            "--user-data-dir=" + profile, "--no-first-run", "--no-default-browser-check", "--disable-sync",
            "--disable-gpu", "--disable-smooth-scrolling", "--force-device-scale-factor=1",
            "--window-size=900,700", "--window-position=80,80", "--app=file:///" + page.Replace('\\', '/')
        }) start.ArgumentList.Add(argument);
        DateTime launchStartedUtc = DateTime.UtcNow;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Edge did not start.");
        Process? ownedBrowser = null;
        DateTime ownedBrowserStartedUtc = default;
        try
        {
            var locatedWindow = await WaitForWindowAsync(fixtureTitle, edge, launchStartedUtc, TimeSpan.FromSeconds(15), ct: TestContext.Current.CancellationToken);
            nint handle = locatedWindow.Handle; ownedBrowser = locatedWindow.Owner;
            Assert.True(handle != 0, "The uniquely titled owned Edge fixture window did not appear; no user browser window was used.");
            Assert.NotNull(ownedBrowser);
            ownedBrowserStartedUtc = ownedBrowser.StartTime.ToUniversalTime();
            await File.WriteAllTextAsync(Path.Combine(evidence!, "browser-ownership.json"), JsonSerializer.Serialize(new
            {
                launcherPid = process.Id, ownerPid = ownedBrowser.Id, launchStartedUtc, ownedBrowserStartedUtc,
                uniqueFixtureTitle = fixtureTitle, executable = ownedBrowser.MainModule!.FileName,
                ownedProfile = profile, windowHandle = handle.ToInt64()
            }, new JsonSerializerOptions { WriteIndented = true }), CancellationToken.None);
            ShowWindow(handle, 4);
            // Only this isolated browser is raised. Do not depend on a foreground
            // request succeeding while another application's window owns focus.
            Assert.True(SetWindowPos(handle, new nint(-1), 80, 80, 900, 700, 0x0010));
            SetForegroundWindow(handle);
            await TitleSettledAsync(handle, "SY=", TestContext.Current.CancellationToken);
            var (client, locatorTarget) = await LocatorReadyAsync(handle, ownedBrowser.Id, evidence!, TestContext.Current.CancellationToken);
            var driver = new ScrollCaptureDriver();
            // Chromium draws its title bar inside the Win32 client. Its title contains scrollY,
            // so client.Y is not the page origin and title-bar pixels must never be the header oracle.
            // Locate the owned page by its exact, 70-physical-pixel blue header instead of assuming
            // a browser-version/theme-specific title-bar height. The inset avoids rounded chrome.
            var locatorRect = locatorTarget.Bounds;
            Assert.Equal(handle, locatorTarget.Hwnd);
            CaptureFrame located = await StableFrameAsync(driver, locatorTarget, TestContext.Current.CancellationToken);
            SaveFrame(located, evidence!, "client-before.png");
            int headerOffset = FindOwnedHeaderOffset(located);
            var headerRect = new PixelRect(locatorRect.X, locatorRect.Y + headerOffset, locatorRect.Width, FixedHeaderHeight);
            // Include the complete fixed header in the actual stitched frames. This exercises automatic
            // fixed-band detection, as well as separately checking that the browser header stays identical.
            var bounds = PixelRect.FromEdges(headerRect.X, headerRect.Y, locatorRect.Right, locatorRect.Bottom);
            ScrollTarget headerTarget = ScrollTarget.Create(headerRect), target = ScrollTarget.Create(bounds);
            Assert.Equal(handle, headerTarget.Hwnd);
            Assert.Equal(handle, target.Hwnd);
            CaptureFrame first = await StableFrameAsync(driver, target, TestContext.Current.CancellationToken);
            var firstHeader = await StableFrameAsync(driver, headerTarget, TestContext.Current.CancellationToken);
            AssertOwnedPagePixels(first);
            Assert.Equal(first.Crop(headerRect).Bgra32, firstHeader.Bgra32);
            SaveFrame(firstHeader, evidence!, "header-before.png");
            SaveFrame(first, evidence!, "step-0.png");
            await File.WriteAllTextAsync(Path.Combine(evidence!, "step-0.txt"),
                $"scrollY=0 title={Title(handle)} client={client} pageHeader={headerRect} target={bounds}{Environment.NewLine}", CancellationToken.None);
            await using var session = await ScrollWorkerSession.StartAsync(first, detectFixedBands: true,
                cancellationToken: TestContext.Current.CancellationToken);
            int accepted = 0; string lastMessage = "";
            for (int step = 1; step <= 8; step++)
            {
                string previousTitle = Title(handle);
                var moved = await driver.AutoStepAsync(target, -240, TestContext.Current.CancellationToken);
                Assert.True(moved.Success, $"The visible owned Edge target did not accept the directed wheel: {moved.Message}");
                string title = await TitleSettledAsync(handle, "SY=", TestContext.Current.CancellationToken, previousTitle);
                int expectedOffset = ScrollY(title) - ScrollY(previousTitle);
                Assert.True(expectedOffset > 0, $"The browser must report forward movement: {previousTitle} -> {title}");
                var frame = await StableFrameAsync(driver, target, TestContext.Current.CancellationToken);
                var progress = await session.AppendAsync(frame, TestContext.Current.CancellationToken);
                lastMessage = progress.Message;
                SaveFrame(frame, evidence!, $"step-{step}.png");
                await File.WriteAllTextAsync(Path.Combine(evidence!, $"step-{step}.txt"),
                    $"step={step} title={title} expectedOffset={expectedOffset} accepted={progress.Accepted} addedRows={progress.AddedRows} headerRows={progress.HeaderRows} footerRows={progress.FooterRows} message={progress.Message}{Environment.NewLine}",
                    CancellationToken.None);
                if (progress.Accepted)
                {
                    Assert.Equal(expectedOffset, progress.AddedRows);
                    Assert.Equal(FixedHeaderHeight, progress.HeaderRows);
                    accepted++; continue;
                }
                break;
            }
            Assert.True(accepted >= 2, $"Only {accepted} browser frames were accepted ({lastMessage}); check evidence directory for per-step diagnostics.");
            var lastHeader = await StableFrameAsync(driver, headerTarget, TestContext.Current.CancellationToken);
            SaveFrame(lastHeader, evidence!, "header-after.png");
            Assert.Equal(firstHeader.Bgra32, lastHeader.Bgra32);
            int heightBeforeReverse = session.Progress.Height;
            int framesBeforeReverse = session.Progress.FrameCount;
            string titleBeforeReverse = Title(handle);
            var reverse = await driver.AutoStepAsync(target, 360, TestContext.Current.CancellationToken);
            Assert.True(reverse.Success, reverse.Message);
            string reversedTitle = await TitleSettledAsync(handle, "SY=", TestContext.Current.CancellationToken, titleBeforeReverse);
            Assert.True(ScrollY(reversedTitle) < ScrollY(titleBeforeReverse));
            var reversedFrame = await StableFrameAsync(driver, target, TestContext.Current.CancellationToken);
            var reversedProgress = await session.AppendAsync(reversedFrame, TestContext.Current.CancellationToken);
            SaveFrame(reversedFrame, evidence!, "reverse.png");
            await File.WriteAllTextAsync(Path.Combine(evidence!, "reverse.txt"),
                $"title={reversedTitle} accepted={reversedProgress.Accepted} addedRows={reversedProgress.AddedRows} message={reversedProgress.Message}{Environment.NewLine}");
            Assert.False(reversedProgress.Accepted, $"Reverse wheel must not be accepted: {reversedProgress.Message}");
            Assert.Equal(heightBeforeReverse, reversedProgress.Height);
            Assert.Equal(framesBeforeReverse, reversedProgress.FrameCount);
            // Finish disposes the worker; reverse-direction validation belongs to the live session.
            var image = await session.FinishAsync(TestContext.Current.CancellationToken);
            Assert.Equal(heightBeforeReverse, image.PixelHeight);
            Assert.True(image.PixelHeight > first.Height * 2, "The stitched browser page must be taller than two viewports.");
            SaveFrame(new CaptureFrame(new(0, 0), image.PixelWidth, image.PixelHeight, image.PixelWidth * 4,
                BitmapPixels(image)), evidence!, "stitched.png");
            await File.WriteAllTextAsync(Path.Combine(evidence!, "summary.txt"),
                $"PASS accepted={accepted} finalTitle={Title(handle)} stitchedHeight={image.PixelHeight}{Environment.NewLine}", CancellationToken.None);
        }
        finally
        {
            // Edge may hand the launch to a new browser process. Only the owner
            // proven by this run's unique title, executable and creation time is
            // eligible for tree cleanup; never enumerate/kill browsers by name.
            if (ownedBrowser is not null)
            {
                try
                {
                    if (!ownedBrowser.HasExited && ownedBrowser.StartTime.ToUniversalTime() == ownedBrowserStartedUtc)
                    {
                        ownedBrowser.Kill(entireProcessTree: true);
                        await ownedBrowser.WaitForExitAsync(CancellationToken.None);
                    }
                }
                catch (InvalidOperationException) { }
                finally { ownedBrowser.Dispose(); }
            }
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    });

    private const int FixedHeaderHeight = 70;
    private static readonly PixelColor HeaderColor = new(0x12, 0x34, 0x56, 0xff);

    private const string Html = """
<!doctype html><html><head><meta charset="utf-8"><title>SnapFusion Scroll Browser Fixture</title>
<style>
html,body{margin:0;padding:0;background:#fff;overflow-x:hidden}
#header{position:fixed;left:0;right:0;top:0;height:70px;background:#123456;color:#fff;font-size:26px;line-height:70px;padding-left:20px;z-index:9}
#content{padding-top:70px}
.row{height:40px;font:16px/40px monospace;color:#fff;padding-left:36px;box-sizing:border-box}
</style></head><body><div id="header">SNAPFUSION FIXED HEADER</div><div id="content"></div>
<script>
let n=0;
function add(k){const box=document.getElementById('content');
for(let i=0;i<k;i++){const d=document.createElement('div');d.className='row';
const r=(n*67)%256,g=(n*131)%256,b=(n*193)%256;
d.style.background='rgb('+r+','+g+','+b+') repeating-linear-gradient(90deg,rgba(0,0,0,0.55) 0 2px,transparent 2px 8px)';
d.textContent='ROW '+n;n++;box.appendChild(d);}}
add(60);
document.title='SnapFusion Scroll Browser Fixture SY=0';
window.addEventListener('scroll',()=>{document.title='SnapFusion Scroll Browser Fixture SY='+Math.round(window.scrollY);
if(window.scrollY>300&&n<100)add(20);});
</script></body></html>
""";

    private static string Title(nint handle)
    {
        var buffer = new StringBuilder(512);
        GetWindowText(handle, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    private static async Task<string> TitleSettledAsync(nint handle, string marker, CancellationToken ct, string? beforeScroll = null)
    {
        string? previous = null;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(8))
        {
            string title = Title(handle);
            if (title.Contains(marker, StringComparison.Ordinal) && title != beforeScroll)
            {
                if (title == previous) return title;
                previous = title;
            }
            await Task.Delay(200, ct);
        }
        throw new TimeoutException($"The owned browser's scroll position did not settle after {beforeScroll ?? "startup"}: {Title(handle)}");
    }

    private static int ScrollY(string title) => int.Parse(title[(title.LastIndexOf("SY=", StringComparison.Ordinal) + 3)..],
        System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<CaptureFrame> StableFrameAsync(ScrollCaptureDriver driver, ScrollTarget target, CancellationToken ct)
    {
        CaptureFrame previous = await driver.CaptureAsync(target, ct);
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(3))
        {
            await Task.Delay(120, ct);
            CaptureFrame next = await driver.CaptureAsync(target, ct);
            if (previous.Bounds == next.Bounds && previous.Bgra32.AsSpan().SequenceEqual(next.Bgra32)) return next;
            previous = next;
        }
        throw new TimeoutException("The owned browser did not present two identical frames after scrolling.");
    }

    private static byte[] BitmapPixels(BitmapSource image)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[checked(image.PixelWidth * image.PixelHeight * 4)];
        converted.CopyPixels(pixels, image.PixelWidth * 4, 0);
        return pixels;
    }

    private static async Task<(nint Handle, Process? Owner)> WaitForWindowAsync(string fixtureTitle, string executable, DateTime launchedUtc, TimeSpan timeout, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < timeout)
        {
            nint handle = FindWindow(null, fixtureTitle);
            if (handle == 0) handle = FindWindow(null, fixtureTitle + " SY=0");
            if (handle != 0)
            {
                ScrollNative.GetWindowThreadProcessId(handle, out uint owner);
                var candidate = Process.GetProcessById(checked((int)owner));
                try
                {
                    // The Windows launcher PID need not be the browser owner PID.
                    // The random title is emitted only by this run's local page.
                    Assert.True(string.Equals(Path.GetFullPath(executable), Path.GetFullPath(candidate.MainModule!.FileName), StringComparison.OrdinalIgnoreCase),
                        "The uniquely titled fixture window is not owned by the expected Edge executable.");
                    DateTime started = candidate.StartTime.ToUniversalTime();
                    Assert.True(started >= launchedUtc && started <= DateTime.UtcNow,
                        $"The fixture browser process predates this launch: owner={owner}, started={started:O}, launched={launchedUtc:O}.");
                    return (handle, candidate);
                }
                catch { candidate.Dispose(); throw; }
            }
            await Task.Delay(100, ct);
        }
        return (0, null);
    }

    private static async Task<(PixelRect Client, ScrollTarget Target)> LocatorReadyAsync(nint handle, int processId, string evidence, CancellationToken ct)
    {
        var observations = new List<object>(); var clock = Stopwatch.StartNew();
        PixelRect? previousClient = null, previousWindow = null; int stable = 0;
        try
        {
            while (clock.Elapsed < TimeSpan.FromSeconds(8))
            {
                ct.ThrowIfCancellationRequested();
                ScrollNative.GetWindowThreadProcessId(handle, out uint owner);
                Assert.Equal((uint)processId, owner);
                PixelRect client = ScrollNative.ClientBounds(handle), window = ScrollNative.WindowBounds(handle);
                nint hitRoot = 0; string? error = null; ScrollTarget? target = null;
                if (client.Width > 60 && client.Height > 34)
                {
                    var bounds = new PixelRect(client.X + 20, client.Y + 4, client.Width - 60, client.Height - 34);
                    hitRoot = ScrollNative.GetAncestor(ScrollNative.WindowFromPoint(new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2)), 2);
                    try
                    {
                        target = ScrollTarget.Create(bounds);
                        if (target.Hwnd != handle) { error = "UnexpectedHitWindow"; target = null; }
                    }
                    catch (ScrollCaptureException failure) { error = failure.Code.ToString(); }
                }
                else error = "ClientTooSmall";
                stable = target is not null && client == previousClient && window == previousWindow ? stable + 1 : 0;
                int cloakResult=DwmGetWindowAttribute(handle,14,out int cloaked,sizeof(int));
                observations.Add(new { elapsedMs = clock.Elapsed.TotalMilliseconds, expectedHwnd = handle.ToInt64(), processId,
                    enabled=IsWindowEnabled(handle),visible=ScrollNative.IsWindowVisible(handle),cloaked,cloakResult,
                    style=GetWindowLongPtrW(handle,-20).ToInt64(),
                    hitRoot = hitRoot.ToInt64(), foreground = GetForegroundWindow().ToInt64(), client, window,
                    dpi = ScrollNative.GetDpiForWindow(handle), stable, error });
                if (target is not null && stable >= 2) return (client, target);
                previousClient = client; previousWindow = window;
                await Task.Delay(120, ct);
            }
            throw new TimeoutException("The owned Edge client geometry and visible capture target did not stabilize; see target-readiness.json.");
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(evidence, "target-readiness.json"), JsonSerializer.Serialize(observations, new JsonSerializerOptions { WriteIndented = true }), CancellationToken.None);
        }
    }

    private static void SaveFrame(CaptureFrame frame, string directory, string name)
    {
        var image = ImageTransfer.ToBitmap(frame);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(Path.Combine(directory, name));
        encoder.Save(stream);
    }

    private static int FindOwnedHeaderOffset(CaptureFrame frame)
    {
        Assert.True(frame.Width >= 640 && frame.Height > FixedHeaderHeight + 80,
            $"The owned Edge viewport is unexpectedly small: {frame.Width}x{frame.Height}.");
        // The rightmost 32 pixels of the inset are well beyond the fixture's heading text and
        // before the scrollbar. Only an uninterrupted exact-color run of the specified CSS height
        // qualifies. Missing, scaled, obscured or duplicate markers are failures, never a skip.
        var runs = new List<(int Start, int Height)>();
        int start = -1;
        for (int y = 0; y <= frame.Height; y++)
        {
            bool matches = y < frame.Height;
            for (int x = frame.Width - 32; matches && x < frame.Width; x++)
                matches = frame.GetPixel(new(frame.Origin.X + x, frame.Origin.Y + y)) == HeaderColor;
            if (matches && start < 0) start = y;
            if (!matches && start >= 0) { runs.Add((start, y - start)); start = -1; }
        }
        Assert.True(runs.Count == 1 && runs[0].Height == FixedHeaderHeight,
            $"Expected one complete {FixedHeaderHeight}px page header; blue runs: {string.Join(", ", runs.Select(run => $"{run.Start}+{run.Height}"))}.");
        return runs[0].Start;
    }

    private static void AssertOwnedPagePixels(CaptureFrame frame)
    {
        Assert.Equal(0, FindOwnedHeaderOffset(frame));
        // Check the header boundaries across the entire ROI, plus the first two actual page rows.
        // This establishes that the origin belongs to the HTML page and that CSS pixels are physical
        // pixels under the forced device scale. It does not accept an arbitrary blue desktop region.
        for (int x = 0; x < frame.Width; x++)
        {
            Assert.Equal(HeaderColor, frame.GetPixel(new(frame.Origin.X + x, frame.Origin.Y)));
            Assert.Equal(HeaderColor, frame.GetPixel(new(frame.Origin.X + x, frame.Origin.Y + FixedHeaderHeight - 1)));
            Assert.Equal(new PixelColor(0, 0, 0, 255),
                frame.GetPixel(new(frame.Origin.X + x, frame.Origin.Y + FixedHeaderHeight + 2)));
        }
        Assert.Contains(Enumerable.Range(0, frame.Width), x =>
            frame.GetPixel(new(frame.Origin.X + x, frame.Origin.Y + FixedHeaderHeight + 42)) == new PixelColor(67, 131, 193, 255));
        Assert.Contains(Enumerable.Range(0, frame.Width), x =>
            frame.GetPixel(new(frame.Origin.X + x, frame.Origin.Y + FixedHeaderHeight / 2)) == new PixelColor(255, 255, 255, 255));
    }

    private static async Task OnSta(Func<Task> action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            SetThreadDpiAwarenessContext(new nint(-4));
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(async () =>
            {
                try { await action(); done.TrySetResult(); }
                catch (Exception error) { done.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(120), TestContext.Current.CancellationToken);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string? className, string windowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder text, int maxCount);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint window,int index);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window,int kind,out int value,int size);
    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);
}
