using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Theory]
    [InlineData(false, 16, 24)]
    [InlineData(true, 16, 24)]
    [InlineData(false, 8, 24)]
    [InlineData(true, 8, 24)]
    [InlineData(false, 8, 72)]
    [InlineData(true, 16, 72)]
    public Task RangeDragFramesKeepFrozenPixelsAnchoredAcrossDirectionChanges(bool diagonal, int intervalMs, int stepPixels) => OnSta(async () =>
    {
        var work = new DisplayGeometryService().GetDisplays().First(display => display.IsPrimary).WorkingArea;
        int width = work.Width, height = work.Height;
        var origin = new PixelPoint(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2);
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int offset = (y * width + x) * 4;
            pixels[offset] = (byte)(24 + x / 17 * 97 % 160);
            pixels[offset + 1] = (byte)(48 + y / 19 * 17 % 100);
            pixels[offset + 2] = (byte)(32 + x / 17 * 53 % 160);
            pixels[offset + 3] = 255;
        }
        var frame = new CaptureFrame(origin, width, height, width * 4, pixels);
        var initial = new PixelRect(origin.X + (width - 160) / 2, origin.Y + 72, 160, 96);
        var scene = NewNativeSurfaceBackdrop();
        var window = new QuickEditWindow(new CaptureSession(frame, initial), NoOutputServices());
        if (!window.AllowsTransparency) window.Background = Brushes.White;
        using var pointer = new NativeSurfacePointer();
        using var stopSampling = new CancellationTokenSource();
        Task<List<(string Stage, CaptureFrame Frame)>>? sampler = null;
        string stage = "before-down";
        try
        {
            _ = window.RunAsync();
            await window.PreviewReady;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            nint own = new WindowInteropHelper(window).Handle, behind = new WindowInteropHelper(scene).Handle;
            var start = new PixelPoint(initial.X + initial.Width / 2, initial.Y + initial.Height / 2);
            int row = initial.Y + 24;
            var center = new PixelPoint(start.X, row);
            var centerColor = frame.GetPixel(center);
            await WaitForOwnedScreenPixel(center, ToColorRef(centerColor), own);
            await pointer.MoveAsync(start, own);
            int placementsBefore = window.NativePlacementCount;
            PixelRect boundsBefore = window.WindowBounds;
            var placements = new List<int>();
            var bounds = new List<PixelRect>();
            var sampleStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var request = new CaptureRequest(new PixelRect(origin.X, row, width, 1));
            var cancellationToken = TestContext.Current.CancellationToken;
            sampler = Task.Run(async () =>
            {
                var samples = new List<(string Stage, CaptureFrame Frame)>();
                var capture = new GdiCaptureProvider();
                while (!stopSampling.IsCancellationRequested)
                {
                    string observedStage = Volatile.Read(ref stage);
                    var sample = await capture.CaptureAsync(request, cancellationToken);
                    samples.Add((observedStage, sample));
                    sampleStarted.TrySetResult();
                    await Task.Delay(2, cancellationToken);
                }
                return samples;
            }, cancellationToken);
            await sampleStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            stage = "mouse-down";
            await NativeMouse(window, 0x0201, Client(start), 1);
            RecordPlacement();
            Assert.True(window.IsMouseCaptured);
            await Task.Delay(35, cancellationToken);

            int steps = Math.Min(15, (width - initial.Width - 32) / (stepPixels * 2));
            int finalSteps = Math.Min(4, steps);
            var offsets = Enumerable.Range(1, steps).Select(step => step * stepPixels)
                .Concat(Enumerable.Range(1, steps * 2).Select(step => (steps - step) * stepPixels))
                .Concat(Enumerable.Range(1, steps + finalSteps).Select(step => (step - steps) * stepPixels)).ToArray();
            var elapsed = Stopwatch.StartNew();
            for (int index = 0; index < offsets.Length; index++)
            {
                var remaining = TimeSpan.FromMilliseconds((index + 1) * intervalMs) - elapsed.Elapsed;
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, cancellationToken);
                int dy = VerticalOffset(offsets[index]);
                stage = $"move-{index + 1}-offset-{offsets[index]},{dy}";
                var point = new PixelPoint(start.X + offsets[index], start.Y + dy);
                await pointer.MoveAsync(point, own);
                SendNativeMouse(window, 0x0200, Client(point), 1);
                RecordPlacement();
                Assert.True(window.IsMouseCaptured);
            }
            stage = "mouse-up";
            var end = new PixelPoint(start.X + offsets[^1], start.Y + VerticalOffset(offsets[^1]));
            await NativeMouse(window, 0x0202, Client(end), 0);
            RecordPlacement();
            Assert.False(window.IsPreviewPending);
            await window.PreviewReady;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(50, cancellationToken);
            stopSampling.Cancel();
            var samples = await sampler;
            sampler = null;

            // A rendered frame may lag one pointer input. Its frozen pixels must still
            // match their physical screen coordinates throughout the entire gesture.
            var failures = new List<string>();
            foreach (var sample in samples)
            {
                int first = 0, last = sample.Frame.Width - 1;
                while (first <= last && IsDesktop(sample.Frame, first)) first++;
                while (last >= first && IsDesktop(sample.Frame, last)) last--;
                if (last - first + 1 < initial.Width - 4 || last - first + 1 > initial.Width + 4)
                {
                    failures.Add($"{sample.Stage}: x={first}..{last}, frozen width {last - first + 1}, expected {initial.Width}.");
                    continue;
                }
                for (int x = first + 3; x <= last - 3; x++)
                {
                    // Stay inside flat stripe centers at fractional display scales.
                    if (x % 17 < 3 || x % 17 > 13) continue;
                    var point = new PixelPoint(origin.X + x, row);
                    var expected = frame.GetPixel(point);
                    var actual = sample.Frame.GetPixel(point);
                    if (actual.R == expected.R && actual.G == expected.G && actual.B == expected.B) continue;
                    failures.Add($"{sample.Stage}: screen {point.X},{point.Y} expected {expected.Hex}, got {actual.Hex}.");
                    break;
                }
            }
            var report = new { diagonal, intervalMs, stepPixels, samples = samples.Count, placementsBefore, placements, boundsBefore, bounds,
                incorrectFrames = failures.Count, examples = failures.Take(12).ToArray() };
            string json = System.Text.Json.JsonSerializer.Serialize(report);
            TestContext.Current.TestOutputHelper?.WriteLine(json);
            string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_DRAG_PRESENTATION_EVIDENCE");
            if (!string.IsNullOrWhiteSpace(evidence))
            {
                string suffix = $"-{(diagonal ? "diagonal" : "horizontal")}-{stepPixels}px-{intervalMs}ms";
                string filename = System.IO.Path.GetFileNameWithoutExtension(evidence) + suffix + System.IO.Path.GetExtension(evidence);
                string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(evidence) ?? "", filename);
                await System.IO.File.WriteAllTextAsync(path, json, cancellationToken);
            }

            var output = new PixelRect(initial.X + offsets[^1], initial.Y + VerticalOffset(offsets[^1]), initial.Width, initial.Height);
            Assert.Equal(output, window.Session.OutputBounds);
            AssertFrozenRangeExport(window, output);
            await WaitForOwnedScreenPixel(new(initial.X + 16, row), 0x00ff00ff, behind);
            Assert.True(samples.Count >= 10, $"Only {samples.Count} desktop frames were observed.");
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures.Take(12)));
            Assert.All(placements, count => Assert.Equal(placementsBefore, count));
            Assert.All(bounds, value => Assert.Equal(boundsBefore, value));

            void RecordPlacement()
            {
                placements.Add(window.NativePlacementCount);
                bounds.Add(window.WindowBounds);
            }

            int VerticalOffset(int dx) => diagonal ? (int)Math.Round(dx * 12d / (steps * stepPixels)) : 0;
        }
        finally
        {
            stopSampling.Cancel();
            try { if (sampler is not null) await sampler; }
            finally { window.CancelSession(); await window.CleanupTask; scene.Close(); }
        }

        Point Client(PixelPoint point) => new((point.X - window.WindowBounds.X) / window.Scale,
            (point.Y - window.WindowBounds.Y) / window.Scale);
        static uint ToColorRef(PixelColor color) => (uint)(color.R | color.G << 8 | color.B << 16);
        static bool IsDesktop(CaptureFrame scan, int x)
        {
            int offset = x * 4;
            return scan.Bgra32[offset] == 255 && scan.Bgra32[offset + 1] == 0 && scan.Bgra32[offset + 2] == 255;
        }
    });

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    public Task FullResolutionFrozenRangePreservesCheckerboardAndProtectedPixels(double scale) => OnSta(() =>
    {
        const int side = 7 * 256; // 49 tiles force ordinary previews to use sampled pixels.
        var origin = new PixelPoint(-1280, -640);
        var source = new CaptureFrame(origin, side, side, side * 4, new byte[side * side * 4]);
        for (int y = 0; y < side; y++)
        for (int x = 0; x < side; x++)
        {
            int index = (y * side + x) * 4;
            byte color = (byte)(((x + y) % 2) * 255);
            source.Bgra32[index] = source.Bgra32[index + 1] = source.Bgra32[index + 2] = color;
            source.Bgra32[index + 3] = 255;
        }
        var protectedArea = new PixelRect(origin.X + 254, origin.Y + 254, 7, 7);
        var preview = new FrozenRangePreview();
        try
        {
            // Changing only the quality mode must replace the previously sampled drawing.
            _ = Draw(false);
            var rendered = Draw(true);
            var actual = new byte[source.Bgra32.Length];
            rendered.CopyPixels(actual, source.Stride, 0);
            var expected = (byte[])source.Bgra32.Clone();
            for (int y = protectedArea.Y; y < protectedArea.Bottom; y++)
                Array.Clear(expected, (y - origin.Y) * source.Stride + (protectedArea.X - origin.X) * 4,
                    protectedArea.Width * 4);
            Assert.Equal(expected, actual);
        }
        finally { preview.ClearRange(); }
        return Task.CompletedTask;

        RenderTargetBitmap Draw(bool fullResolution)
        {
            preview.ShowRange(source, source.Bounds, protectedArea, source.Origin, scale, fullResolution: fullResolution);
            var size = new Size(side / scale, side / scale);
            preview.Measure(size);
            preview.Arrange(new Rect(size));
            preview.UpdateLayout();
            var target = new RenderTargetBitmap(side, side, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            target.Render(preview);
            return target;
        }
    });
}
