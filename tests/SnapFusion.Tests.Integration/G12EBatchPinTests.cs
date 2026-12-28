using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

/// <summary>G12E: batch pinning of multiple image files with per-file failure isolation, cancellation and read-only sources.
/// Scope decision recorded in tasks/Handoff-G12-P2.md: the minimal batch verb is import-as-pins; further batch verbs remain pending product confirmation.</summary>
[Collection("desktop-fixtures")]
public sealed class G12EBatchPinTests
{
    [Fact]
    public Task BatchPinsValidFilesAndIsolatesUnreadableOne() => OnSta(async () =>
    {
        string database = Path.Combine(Path.GetTempPath(), "SnapFusionG12E", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(database);
        string first = Path.Combine(database, "a.png"), second = Path.Combine(database, "b.jpg"), broken = Path.Combine(database, "c.png");
        WritePng(first); WritePng(second); await File.WriteAllTextAsync(broken, "this is not an image");
        byte[] beforeA = await File.ReadAllBytesAsync(first), beforeB = await File.ReadAllBytesAsync(second);
        var window = new WorkbenchWindow(false, database) { ShowActivated = false };
        try
        {
            await window.PinFilesAsync(() => new[] { first, broken, second });
            var manager = Pins(window);
            Assert.Equal(2, manager.Count);
            Assert.Equal(beforeA, await File.ReadAllBytesAsync(first));
            Assert.Equal(beforeB, await File.ReadAllBytesAsync(second));
            Assert.False(window.IsImportPending);
        }
        finally { await CloseQuietlyAsync(window); try { Directory.Delete(database, recursive: true); } catch (IOException) { } }
    });

    [Fact]
    public Task CancellationStopsBatchAndKeepsAlreadyPinned() => OnSta(async () =>
    {
        string database = Path.Combine(Path.GetTempPath(), "SnapFusionG12E", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(database);
        var blocking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string first = Path.Combine(database, "a.png"), second = Path.Combine(database, "b.png"), third = Path.Combine(database, "c.png");
        WritePng(first); WritePng(second); WritePng(third);
        var window = new WorkbenchWindow(false, database) { ShowActivated = false };
        try
        {
            static async System.Threading.Tasks.Task<BitmapSource> Load(string path, CancellationToken token, TaskCompletionSource gate)
            {
                if (path.EndsWith("b.png")) { gate.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                return await SnapFusion.App.Services.ImageTransfer.LoadFileAsync(path, cancellationToken: token);
            }
            var batch = window.PinFilesAsync(() => new[] { first, second, third }, (path, token) => Load(path, token, blocking));
            await blocking.Task.WaitAsync(TimeSpan.FromSeconds(10));
            window.CancelCurrentImport();
            await batch.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, Pins(window).Count);
            Assert.False(window.IsImportPending);
        }
        finally { await CloseQuietlyAsync(window); try { Directory.Delete(database, recursive: true); } catch (IOException) { } }
    });

    [Fact]
    public Task EmptySelectionCreatesNothing() => OnSta(async () =>
    {
        string database = Path.Combine(Path.GetTempPath(), "SnapFusionG12E", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(database);
        var window = new WorkbenchWindow(false, database) { ShowActivated = false };
        try
        {
            await window.PinFilesAsync(() => null);
            await window.PinFilesAsync(() => Array.Empty<string>());
            Assert.Equal(0, Pins(window).Count);
        }
        finally { await CloseQuietlyAsync(window); try { Directory.Delete(database, recursive: true); } catch (IOException) { } }
    });

    private static PinManager Pins(WorkbenchWindow window) =>
        (PinManager)typeof(WorkbenchWindow).GetField("pins", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    private static async Task CloseQuietlyAsync(WorkbenchWindow window)
    {
        // Closing the window also starts ExitAsync. Calling both raced the
        // persistence checkpoint against removal of the fixture directory.
        await window.CloseSessionAsync();
        Assert.Equal(0, Pins(window).Count);
    }

    private static void WritePng(string path)
    {
        byte[] pixels = new byte[16 * 16 * 4];
        for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 40; pixels[i + 1] = 120; pixels[i + 2] = 210; pixels[i + 3] = 255; }
        var bitmap = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 16 * 4);
        using var stream = File.Create(path);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(stream);
    }

    private static async Task OnSta(Func<Task> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint previous = SetThreadDpiAwarenessContext(new nint(-4));
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            Exception? failure = null;
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); }
                catch (Exception error) { failure = error; }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            try { Dispatcher.Run(); }
            catch (Exception error) { failure ??= error; }
            finally { SetThreadDpiAwarenessContext(previous); }
            if (failure is not null) completed.TrySetException(failure);
            else completed.TrySetResult();
        }) { IsBackground = true, Name = "SnapFusion isolated batch pin test" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(40), TestContext.Current.CancellationToken);
    }

    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
}
