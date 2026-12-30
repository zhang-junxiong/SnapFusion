using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App.Diagnostics;

/// <summary>Only enabled in an isolated diagnostic process. No global shortcuts or real user content.</summary>
internal static class SessionPerformanceProbe
{
    internal sealed record Memory(string Stage, long WorkingSet, long PrivateBytes, int Handles, long ManagedBytes);
    internal static Memory Read(string stage)
    {
        using var p = Process.GetCurrentProcess();
        return new(stage,p.WorkingSet64,p.PrivateMemorySize64,p.HandleCount,GC.GetTotalMemory(false));
    }

    internal static async Task<int> RunAsync(string folder)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new IOException("NEW_DIRECTORY_REQUIRED");
        Directory.CreateDirectory(folder);
        string data = Path.Combine(folder,"profile");
        new AppSettingsStore(Path.Combine(data,"config.json")).Save(new()
        {
            CaptureHotkeyEnabled=false, PinVisibilityHotkeyEnabled=false, PinTopmostHotkeyEnabled=false,
            PinRecoverHotkeyEnabled=false, RestorePins=false, HistoryEnabled=false
        });
        var snapshots = new List<Memory>();
        using var host = Process.GetCurrentProcess();
        var start = host.StartTime.ToUniversalTime();
        var window = new WorkbenchWindow(false,data) { ShowActivated=false, ShowInTaskbar=false };
        double? firstFrameMs = null;
        double ocrMs = 0;
        long peakWorkerPrivate = 0, peakWorkerWorkingSet = 0, peakCombinedPrivate = 0;
        string? failure = null;
        int samples = 0;
        try
        {
            var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.ContentRendered += (_,_) => rendered.TrySetResult();
            window.Show();
            await rendered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            firstFrameMs = (DateTime.UtcNow-start).TotalMilliseconds;
            await window.PersistenceReady;
            snapshots.Add(Read("firstFrame"));
            window.Hide();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(5000);
            snapshots.Add(Read("hidden5s"));
            if (!window.IsTrayRegistered) throw new InvalidOperationException("TRAY_NOT_REGISTERED");
            using var worker = new WorkerClient();
            var fixture = M4Probe.Fixture();
            long qpc = Stopwatch.GetTimestamp();
            var task = worker.RunAsync(new(WorkerOperation.Ocr, fixture.PixelWidth, fixture.PixelHeight),M4Probe.Pixels(fixture));
            while (!task.IsCompleted)
            {
                if (worker.ActiveProcessId is int id)
                {
                    try
                    {
                        using var child = Process.GetProcessById(id);
                        long bytes = child.PrivateMemorySize64;
                        host.Refresh();
                        peakCombinedPrivate = Math.Max(peakCombinedPrivate,host.PrivateMemorySize64 + bytes);
                        peakWorkerPrivate = Math.Max(peakWorkerPrivate,bytes);
                        peakWorkerWorkingSet = Math.Max(peakWorkerWorkingSet,child.WorkingSet64);
                        samples++;
                    }
                    catch (Exception e) when(e is ArgumentException or InvalidOperationException or Win32Exception) { }
                }
                await Task.WhenAny(task,Task.Delay(20));
            }
            var result = await task;
            ocrMs = Stopwatch.GetElapsedTime(qpc).TotalMilliseconds;
            if (!result.Message.Success || samples == 0) throw new InvalidDataException("OCR_WORKER_NOT_OBSERVED");
            await Task.Delay(1000);
            snapshots.Add(Read("afterOcrExit"));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { failure = e.GetType().Name; }
        finally { await window.CloseSessionAsync(); }
        await File.WriteAllBytesAsync(Path.Combine(folder,"report.json"),JsonSerializer.SerializeToUtf8Bytes(new
        {
            start, firstFrameMs, failure, memoryPriority=ProcessTuning.ReadMemoryPriority(), snapshots, ocrMs, samples, peakWorkerPrivate, peakWorkerWorkingSet, peakCombinedPrivate,
            scope="Process creation to ContentRendered with isolated settings; tray idle for five seconds, synthetic local OCR. Observed worker peaks at ~20ms intervals, OS file caches unchanged."
        },new JsonSerializerOptions { WriteIndented=true }));
        return failure is null ? 0 : 1;
    }
}
