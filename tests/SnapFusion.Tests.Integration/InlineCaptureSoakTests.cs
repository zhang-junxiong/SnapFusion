using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    /// <summary>
    /// UX-AT-13 bounded regression: generated frozen pixels, physical selection model and
    /// owned-HWND messages. Output reaches a test callback, never the system clipboard.
    /// This does not claim physical input, desktop capture or an eight-hour soak.
    /// </summary>
    [Fact]
    public async Task FiftyQuickEditRangeAnnotationOutputAndCancelCyclesReleaseTheirResources()
    {
        // GetGuiResources counts the entire process. Other WPF fixtures, their
        // dispatchers and pending finalizers must not change this test's baseline.
        const string hostFlag = "SNAPFUSION_ISOLATED_QUICK_SOAK";
        if (Environment.GetEnvironmentVariable(hostFlag) == "1")
        {
            await MeasureQuickEditResourcesAsync();
            return;
        }
        string assembly = typeof(InlineCaptureEditingTests).Assembly.Location;
        const string method = nameof(FiftyQuickEditRangeAnnotationOutputAndCancelCyclesReleaseTheirResources);
        string report = Path.Combine(Path.GetTempPath(), $"SnapFusion-quick-soak-{Guid.NewGuid():N}.xml");
        var start = new ProcessStartInfo(Path.ChangeExtension(assembly, ".exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = AppContext.BaseDirectory
        };
        start.Environment[hostFlag] = "1";
        foreach (string argument in new[] { "-noLogo", "-noColor", "-parallelMode", "none", "-method",
            $"{typeof(InlineCaptureEditingTests).FullName}.{method}", "-result-xml", report }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Quick-edit resource probe did not start.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(200));
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var stderr = process.StandardError.ReadToEndAsync(deadline.Token);
            await process.WaitForExitAsync(deadline.Token);
            string log = await stdout + await stderr;
            Assert.True(process.ExitCode == 0 && File.Exists(report), log);
            var result = Assert.Single(XDocument.Load(report).Descendants("test"));
            Assert.Equal(method, (string?)result.Attribute("method"));
            Assert.Equal("Pass", (string?)result.Attribute("result"));
            string evidence = (string?)result.Element("output") ?? "";
            Assert.Contains("cycles=50", evidence);
            TestContext.Current.TestOutputHelper?.WriteLine(evidence);
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None); }
            File.Delete(report);
        }
    }

    private static Task MeasureQuickEditResourcesAsync() => OnSoakSta(async token =>
    {
        string[] tools = ["矩形", "椭圆", "箭头", "画笔", "马赛克"];
        // Warm each renderer/tool path before measuring the first retained-resource allowance.
        foreach (string tool in tools) await RunSoakRoundAsync(tool, copy: true, token);
        await SettleSoakGraphicsAsync(collect: true);
        using var process = Process.GetCurrentProcess();
        uint initialGdi = GetSoakGuiResources(process.Handle, 0), fixedBaseline = 0;
        var copied = tools.ToDictionary(tool => tool, _ => 0);
        var cancelled = tools.ToDictionary(tool => tool, _ => 0);
        var report = new List<string>();
        int completed = 0;
        for (int batch = 0; batch < 5; batch++)
        {
            var references = new List<SoakReferences>();
            for (int index = 0; index < 10; index++)
            {
                token.ThrowIfCancellationRequested();
                int round = batch * 10 + index;
                string tool = tools[round % tools.Length];
                bool copy = round % 2 == 0;
                references.Add(await RunSoakRoundAsync(tool, copy, token));
                (copy ? copied : cancelled)[tool]++;
                completed++;
            }
            await SettleSoakGraphicsAsync(collect: false);
            uint settled = GetSoakGuiResources(process.Handle, 0);
            if (batch == 0)
            {
                Assert.True(settled <= initialGdi + 16,
                    $"Quick-edit first batch GDI grew from {initialGdi} to {settled}; shared-resource allowance=16.");
                fixedBaseline = settled;
            }
            // Freeze the pre-GC measurement above. Check that same value after also
            // collecting retention evidence so a failure identifies transient vs retained handles.
            await SettleSoakGraphicsAsync(collect: true);
            foreach (var reference in references)
            {
                Assert.False(reference.Window.TryGetTarget(out _), "A closed quick-edit window remained rooted.");
                Assert.False(reference.Frame.TryGetTarget(out _), "The generated desktop frame remained rooted.");
                Assert.False(reference.Region.TryGetTarget(out _), "The selected frame remained rooted.");
                Assert.False(reference.Document.TryGetTarget(out _), "The closed annotation document remained rooted.");
                Assert.False(reference.SourceImage.TryGetTarget(out _), "The source WPF bitmap remained rooted.");
                if (reference.OutputImage is { } output)
                    Assert.False(output.TryGetTarget(out _), "A composed output bitmap remained rooted after its callback returned.");
            }
            uint collected = GetSoakGuiResources(process.Handle, 0);
            if (batch!=0) Assert.True(settled <= fixedBaseline + 4,
                $"Quick-edit batch {batch + 1} GDI={settled}, fixed first-batch baseline={fixedBaseline}; allowance=4 without GC. After collection={collected}. Prior batches: {string.Join(" | ",report)}");
            Assert.True(collected <= fixedBaseline + 4,
                $"Quick-edit batch {batch + 1} GDI after collection={collected}; fixed baseline={fixedBaseline}.");
            process.Refresh();
            report.Add($"batch={batch + 1};cycles={completed};initialGdi={initialGdi};fixedFirstBatchGdi={fixedBaseline};noGcGdi={settled};afterGcGdi={collected};user={GetSoakGuiResources(process.Handle, 1)};handles={process.HandleCount};privateBytes={process.PrivateMemorySize64};allWindowAndImageReferencesReleased=true");
        }
        Assert.Equal(50, completed);
        foreach (string tool in tools) { Assert.Equal(5, copied[tool]); Assert.Equal(5, cancelled[tool]); }
        TestContext.Current.TestOutputHelper?.WriteLine("UX-AT-13: 50 measured cycles after five warm-ups; range adjusted and one annotation committed each cycle; 25 composed outputs to a test callback and 25 cancellations. Selection uses the physical-pixel model; editing uses owned HWND messages. No global cursor movement, real clipboard/file output, captured desktop or physical-input claim.");
        foreach (string sample in report) TestContext.Current.TestOutputHelper?.WriteLine(sample);
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<SoakReferences> RunSoakRoundAsync(string tool, bool copy, CancellationToken token)
    {
        var seed = InputSession();
        var pixels = new byte[seed.Source.Bgra32.Length];
        for (int y = 0; y < seed.Source.Height; y++)
        for (int x = 0; x < seed.Source.Width; x++)
        {
            int offset = (y * seed.Source.Width + x) * 4;
            bool alternate = (x + y) % 2 == 0;
            pixels[offset] = alternate ? (byte)32 : (byte)210;
            pixels[offset + 1] = alternate ? (byte)80 : (byte)180;
            pixels[offset + 2] = alternate ? (byte)24 : (byte)200;
            pixels[offset + 3] = 255;
        }
        var frame = new CaptureFrame(seed.Source.Origin, seed.Source.Width, seed.Source.Height, seed.Source.Stride, pixels);
        var selection = new SelectionModel(frame.Bounds);
        selection.BeginDrag(seed.Selection.Origin);
        selection.UpdateDrag(new PixelPoint(seed.Selection.Right, seed.Selection.Bottom));
        selection.EndDrag();
        Assert.Equal(seed.Selection, selection.Selection);
        var session = new CaptureSession(frame, selection.Selection!.Value);
        int callbacks = 0;
        int outputWidth = 0, outputHeight = 0;
        bool outputFrozen = false, outputPixelsChanged = false;
        WeakReference<BitmapSource>? outputReference = null;
        var window = new QuickEditWindow(session, new QuickEditServices
        {
            CopyAsync = (bitmap, outputToken) =>
            {
                outputToken.ThrowIfCancellationRequested();
                callbacks++;
                outputFrozen = bitmap.IsFrozen;
                outputWidth = bitmap.PixelWidth; outputHeight = bitmap.PixelHeight;
                var frozenCrop = session.Region.Crop(session.OutputBounds);
                var formatted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
                byte[] actual = new byte[formatted.PixelWidth * formatted.PixelHeight * 4];
                formatted.CopyPixels(actual, formatted.PixelWidth * 4, 0);
                outputPixelsChanged = !actual.AsSpan().SequenceEqual(frozenCrop.Bgra32);
                outputReference = new WeakReference<BitmapSource>(bitmap);
                return Task.CompletedTask;
            },
            PinAsync = (_, _, _) => throw new InvalidOperationException("The resource probe must not create pins."),
            SaveAsync = (_, _) => throw new InvalidOperationException("The resource probe must not open file dialogs.")
        });
        try
        {
            Task<InlineEditOutcome> outcome = window.RunAsync(token);
            await Ready(window);
            var original = (BitmapSource)Descendants<Image>(window).Single().Source;
            var sourceReference = new WeakReference<BitmapSource>(original);
            nint handle = new WindowInteropHelper(window).Handle;
            await NativeClick(window, "调整范围");
            await NativeDrag(window, ImagePoint(window, 1, 1), ImagePoint(window, 6, 6));
            Assert.Equal(new ImageCrop(6, 6, session.Region.Width - 6, session.Region.Height - 6), session.Crop);
            await NativeClick(window, tool);
            await NativeDrag(window, ImagePoint(window, 15, 15), ImagePoint(window, 65, 55));
            Assert.Single(session.Document.Items);
            Assert.True(session.Document.CanUndo);
            if (copy) await NativeClick(window, "复制");
            else NativeKey(window, 0x1B);
            var result = await outcome.WaitAsync(TimeSpan.FromSeconds(5), token);
            await window.CleanupTask.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(copy ? InlineEditOutcomeKind.Copied : InlineEditOutcomeKind.Cancelled, result.Kind);
            Assert.Equal(copy ? 1 : 0, callbacks);
            if (copy)
            {
                Assert.True(outputFrozen);
                Assert.Equal(session.Crop.Width, outputWidth); Assert.Equal(session.Crop.Height, outputHeight);
                Assert.True(outputPixelsChanged, $"{tool} output omitted its annotation.");
            }
            Assert.Equal(CaptureSessionState.Closed, session.State);
            Assert.False(window.IsVisible); Assert.False(G02TestSupport.IsWindow(handle));
            return new(new(window), new(frame), new(session.Region), new(session.Document), sourceReference, outputReference);
        }
        finally
        {
            window.CancelSession();
            await window.CleanupTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private sealed record SoakReferences(WeakReference<QuickEditWindow> Window, WeakReference<CaptureFrame> Frame,
        WeakReference<CaptureFrame> Region, WeakReference<AnnotationDocument> Document,
        WeakReference<BitmapSource> SourceImage, WeakReference<BitmapSource>? OutputImage);

    private static async Task SettleSoakGraphicsAsync(bool collect)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(150, TestContext.Current.CancellationToken);
        G02TestSupport.DwmFlush();
        if (!collect) return;
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        await Task.Delay(150, TestContext.Current.CancellationToken);
        G02TestSupport.DwmFlush();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static async Task OnSoakSta(Func<CancellationToken, Task> action)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(150));
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            Exception? failure = null;
            nint previousDpi = G02TestSupport.SetThreadDpiAwarenessContext(-4);
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                dispatcher.BeginInvoke(new Action(async () =>
                {
                    try { await action(lifetime.Token); }
                    catch (Exception error) { failure = error; }
                    finally
                    {
                        try { await CleanupInlineFixturesAsync(); }
                        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
                        dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    }
                }));
                Dispatcher.Run();
            }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            finally
            {
                G02TestSupport.SetThreadDpiAwarenessContext(previousDpi);
                if (failure is null) completed.TrySetResult(); else completed.TrySetException(failure);
            }
        }) { IsBackground = true, Name = "SnapFusion quick-edit 50-cycle regression" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        try { await completed.Task.WaitAsync(TimeSpan.FromSeconds(180), TestContext.Current.CancellationToken); }
        finally { lifetime.Cancel(); }
    }

    [DllImport("user32.dll", EntryPoint = "GetGuiResources")]
    private static extern uint GetSoakGuiResources(nint process, uint flags);
}
