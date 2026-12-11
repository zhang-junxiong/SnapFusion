using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App.Diagnostics;

/// <summary>Own synthetic images and native windows only. Does not read screen pixels or the clipboard.</summary>
public static class M2Probe
{
    public static async Task<int> RunAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        using var process = Process.GetCurrentProcess();
        var window = new WorkbenchWindow(exitOnClose: false);
        using var pins = new PinManager();
        var checks = new Dictionary<string, bool>();
        string stage = "editor";
        try
        {
            window.SetImage(Fixture(960, 540, 0));
            var editor = window.Editor!;
            var tools = Enum.GetValues<AnnotationKind>().Where(kind => kind is not (AnnotationKind.Smudge or AnnotationKind.Magnify or AnnotationKind.Highlighter)).ToArray();
            for (int index = 0; index < tools.Length; index++)
            {
                editor.Document.Add(new AnnotationObject
                {
                    Kind = tools[index], Bounds = new AnnotationRect(28 + index % 3 * 310, 26 + index / 3 * 170, 260, 120),
                    Color = "#EF4444", StrokeWidth = 5, Text = "本地合成测试\nSnapFusion", FontSize = 26, Number = 7,
                    Points = tools[index] == AnnotationKind.Pen ? [new(0, .8), new(.3, .1), new(.6, .9), new(1, .2)] : []
                });
            }
            window.Show();
            await Idle(window.Dispatcher);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            ImageTransfer.Save(bitmap, Path.Combine(directory, "editor-workbench.png"));
            BitmapSource output = editor.Export();
            ImageTransfer.Save(output, Path.Combine(directory, "annotation-export.png"));
            checks["workbenchEditorVisible"] = editor.IsVisible && editor.ActualWidth > 0 && editor.ActualHeight > 0;
            checks["allNineAnnotationKindsStored"] = editor.Document.Items.Select(x => x.Kind).Distinct().Count() == 9;
            checks["flattenedImageDimensions"] = output.PixelWidth == 960 && output.PixelHeight == 540;
            window.Hide();

            stage = "pin-create";
            var work = new DisplayGeometryService().GetDisplays()[0].WorkingArea;
            var warmPin = pins.Create(Fixture(640, 360, 99), new PixelPoint(work.X + 30, work.Y + 30));
            await Settle(window.Dispatcher);
            warmPin.Close();
            await Settle(window.Dispatcher);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            await Settle(window.Dispatcher);
            process.Refresh();
            long beforePrivate = process.PrivateMemorySize64;
            uint beforeGdi = GetGuiResources(process.Handle, 0);
            var timer = Stopwatch.StartNew();
            for (int index = 0; index < 20; index++)
            {
                pins.Create(Fixture(640, 360, index + 1), new PixelPoint(work.X + 30 + index % 5 * 40, work.Y + 30 + index / 5 * 40));
            }
            await Idle(window.Dispatcher);
            double createMilliseconds = timer.Elapsed.TotalMilliseconds;
            process.Refresh();
            long twentyPrivate = process.PrivateMemorySize64;
            long twentyWorkingSet = process.WorkingSet64;
            var handles = pins.Windows.Select(x => x.WindowHandle).ToArray();
            var samples = new List<double>();
            stage = "pin-interaction";
            foreach (var pin in pins.Windows)
            {
                timer.Restart();
                pin.SetZoom(.75); pin.SetOpacity(.75); pin.SetPassThrough(true);
                await Idle(window.Dispatcher);
                samples.Add(timer.Elapsed.TotalMilliseconds);
            }
            checks["twentyRealVisibleWindows"] = pins.Count == 20 && pins.Windows.All(x => x.IsVisible && IsWindow(x.WindowHandle));
            checks["twentyPassThroughEnabled"] = pins.Windows.All(x => x.IsPassThrough);
            pins.ExitAllPassThrough();
            checks["twentyPassThroughRecovered"] = pins.Windows.All(x => !x.IsPassThrough);
            pins.CloseAll();
            stage = "pin-close";
            await Idle(window.Dispatcher);
            checks["twentyNativeWindowsReleased"] = handles.All(x => !IsWindow(x)) && pins.Count == 0;
            uint immediateGdi = GetGuiResources(process.Handle, 0);
            await Settle(window.Dispatcher);
            uint settledGdi = GetGuiResources(process.Handle, 0);
            // WPF initializes shared process resources on the first concurrent batch.
            // Keep that measured cost separate from the fixed-baseline repeated-batch gate.
            checks["coldConcurrentBatchGdiGrowthAtMostSixteen"] = settledGdi <= beforeGdi + 16;
            process.Refresh();
            long closedPrivate = process.PrivateMemorySize64;
            long closedWorkingSet = process.WorkingSet64;
            // Diagnostic comparison only. Production Close never forces global collection.
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            await Settle(window.Dispatcher);
            uint afterGdi = GetGuiResources(process.Handle, 0);
            var closedBatchGdi = new List<uint> { settledGdi };
            bool repeatedWindowsReleased = true;
            stage = "pin-repeated-batches";
            for (int round = 2; round <= 5; round++)
            {
                for (int index = 0; index < 20; index++)
                    pins.Create(Fixture(640, 360, round * 20 + index), new PixelPoint(work.X + 30 + index % 5 * 40, work.Y + 30 + index / 5 * 40));
                await Settle(window.Dispatcher);
                var batchHandles = pins.Windows.Select(x => x.WindowHandle).ToArray();
                foreach (var pin in pins.Windows) { pin.SetZoom(.75); pin.SetOpacity(.75); pin.SetPassThrough(true); }
                await Settle(window.Dispatcher);
                pins.ExitAllPassThrough(); pins.CloseAll();
                await Settle(window.Dispatcher);
                repeatedWindowsReleased &= batchHandles.All(x => !IsWindow(x));
                closedBatchGdi.Add(GetGuiResources(process.Handle, 0));
            }
            checks["fiveBatchesOfTwentyNativeWindowsReleased"] = repeatedWindowsReleased && pins.Count == 0;
            checks["subsequentBatchesStayWithinFourOfFixedFirstBatch"] = closedBatchGdi.Skip(1).All(x => x <= settledGdi + 4);
            samples.Sort();
            await File.WriteAllTextAsync(Path.Combine(directory, "m2-probe.json"), JsonSerializer.Serialize(new
            {
                timestampUtc = DateTimeOffset.UtcNow, checks, passed = checks.Values.All(x => x),
                twentyPinSourceWidth = 640, twentyPinSourceHeight = 360, distinctSourceImages = 20,
                createTwentyMilliseconds = createMilliseconds, beforePrivateBytes = beforePrivate,
                twentyPrivateBytes = twentyPrivate, twentyWorkingSetBytes = twentyWorkingSet,
                closedBeforeCollectionPrivateBytes = closedPrivate, closedBeforeCollectionWorkingSetBytes = closedWorkingSet,
                combinedZoomOpacityStyleP95Milliseconds = samples[(int)Math.Ceiling(samples.Count * .95) - 1],
                beforeGdi, immediateGdi, settledGdi, afterGdi, closedBatchGdi,
                evidence = "Actual Windows WPF windows using synthetic images only. API-driven zoom/style changes; no real pointer gestures, external pass-through, multi-monitor or long-run claim. Memory includes editor/workbench. First-batch cold GDI growth is reported separately with a 16-handle budget; subsequent four batches have a fixed first-batch baseline +4 gate, without forced GC between batches. The first-batch diagnostic comparison includes test-only GC; production never forces GC."
            }, new JsonSerializerOptions { WriteIndented = true }));
            return checks.Values.All(x => x) ? 0 : 1;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "m2-probe.json"), JsonSerializer.Serialize(new
            {
                timestampUtc = DateTimeOffset.UtcNow, passed = false, checks, stage,
                errorType = error.GetType().Name, error.HResult
            }, new JsonSerializerOptions { WriteIndented = true }));
            return 2;
        }
        finally { pins.CloseAll(); window.Close(); }
    }

    private static Task Idle(Dispatcher dispatcher) => dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;
    private static async Task Settle(Dispatcher dispatcher)
    {
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(50);
            await Idle(dispatcher);
            DwmFlush();
        }
    }
    private static BitmapSource Fixture(int width, int height, int seed)
    {
        var bytes = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int offset = (y * width + x) * 4;
            bool cell = (x / 12 + y / 12 + seed) % 2 == 0;
            bytes[offset] = (byte)(cell ? 222 : 196); bytes[offset + 1] = (byte)(cell ? 235 : 210);
            bytes[offset + 2] = (byte)(cell ? 239 : 216); bytes[offset + 3] = 255;
        }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bytes, width * 4);
        bitmap.Freeze(); return bitmap;
    }
    [DllImport("user32.dll")] private static extern uint GetGuiResources(nint process, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
}
