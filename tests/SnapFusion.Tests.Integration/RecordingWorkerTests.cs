using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Recording.Journal;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    public Task TrialStopsAtThreeSecondsPreservesFirstFrameAndWritesNoJob() => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        string root = Path.Combine(directory.Path, "jobs");
        var fixture = Fixture();
        RecordingWindow? ui = null;
        try
        {
            fixture.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            ui = new RecordingWindow(root, Target(fixture)) { Left = 520, Top = 80 };
            ui.Show(); await ui.PendingOperation;
            Descendants(ui).OfType<CheckBox>().Single(c => Equals(c.Content, "录入鼠标指针")).IsChecked = false;
            await Click(ui, "试录 3 秒");
            Assert.True(ui.CurrentStatus.IsTrial);
            var timer = Stopwatch.StartNew();
            while (ui.CurrentStatus.State == RecordingState.Recording && timer.Elapsed < TimeSpan.FromSeconds(12))
                await Task.Delay(80, TestContext.Current.CancellationToken);
            await ui.PendingOperation;
            var state = ui.CurrentStatus;
            Assert.Equal(RecordingState.Recorded, state.State);
            Assert.Null(state.JobId);
            Assert.Equal(0, state.StoredBytes);
            Assert.InRange(state.SampleCount, 2, RecordingTrial.MaxSamples);
            Assert.Equal(RecordingTrial.Duration, state.DurationTicks);
            Assert.Empty(RecordingJournal.ListJobs(root));
            await Click(ui, "回放试录"); await Task.Delay(350, TestContext.Current.CancellationToken);
            await Click(ui, "查看首帧");
            var img = Assert.IsAssignableFrom<BitmapSource>(Descendants(ui).OfType<Image>().Single(i=>i.Source != null).Source);
            var px = new byte[4];
            img.CopyPixels(new Int32Rect(20,20,1,1),px,4,0);
            Assert.Equal(new byte[]{60,40,220,255}, px);
            await Click(ui, "清除试录");
            Assert.Empty(RecordingJournal.ListJobs(root));
            Assert.Equal(RecordingState.Ready, ui.CurrentStatus.State);
            await ui.SuspendForCoreCaptureAsync(); ui.ResumeAfterCoreCapture();
            Assert.Null(ui.CurrentStatus.PreviewBgra32);
            Assert.DoesNotContain(Descendants(ui).OfType<Image>(), item => item.Source is not null);
        }
        finally { if (ui is not null) {ui.Close();await ui.CleanupTask;} fixture.Close(); }
    });

    [Fact]
    public Task CoreCaptureEndsTrialWithoutDiscardingRealRecordings() => OnSta(async () =>
    {
        using var folder = new TestDirectory();
        var root = Path.Combine(folder.Path,"jobs");
        var fixture = Fixture();
        try
        {
            fixture.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await using var client = await RecordingWorkerClient.ConnectAsync(root);
            var token = TestContext.Current.CancellationToken;
            var target = Target(fixture);
            Assert.True((await client.SendAsync(new(RecordingOperation.Start,target,new(5,1280,false)),token)).Success);
            await Until(client,s=>s.FrameCount>0);
            var real = await client.SendAsync(new(RecordingOperation.Stop),token);
            Assert.True((await client.SendAsync(new(RecordingOperation.StartTrial,target,new(5,1280,false)),token)).IsTrial);
            await Until(client,s=>s.FrameCount>0);
            await client.PauseForCoreCaptureAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(RecordingState.Recorded,client.Status.State);
            Assert.True(client.Status.IsTrial);
            var trial = await client.TakeTrialAsync(token);
            try { Assert.True(trial.Pixels.Length > 0); }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(trial.Pixels); }
            Assert.Null(client.Status.PreviewBgra32);
            Assert.Equal(RecordingState.Ready, client.Status.State);
            Assert.Equal(real.JobId,Assert.Single(RecordingJournal.ListJobs(root)).Id);
        }
        finally {fixture.Close();}
    });

    [Fact]
    public Task HdCaptureThenEncodeCompletesInsideTheExistingWorkerMemoryLimit() => OnSta(async () =>
    {
        using var directory=new TestDirectory();string root=Path.Combine(directory.Path,"jobs");var fixture=Fixture(new PixelRect(60,60,1920,1080));fixture.Show();
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};bool alternate=false;
        timer.Tick+=(_,_)=>{alternate=!alternate;fixture.Background=alternate?Brushes.CornflowerBlue:Brushes.DarkOrange;};timer.Start();
        try
        {
            await Task.Delay(200);
            Assert.Equal(new PixelRect(60,60,1920,1080), ScrollNative.WindowBounds(new WindowInteropHelper(fixture).Handle));
            await using var client=await RecordingWorkerClient.ConnectAsync(root);
            Assert.True((await client.SendAsync(new(RecordingOperation.Start,Target(fixture),new(30,1920,false)))).Success);
            await Until(client,x=>x.FrameCount>=100);var stopped=await client.SendAsync(new(RecordingOperation.Stop));
            Assert.Equal(1920,stopped.Width);Assert.Equal(1080,stopped.Height);
            Assert.True((await client.SendAsync(new(RecordingOperation.Encode,JobId:stopped.JobId,Format:RecordingFormat.Mp4))).Success);
            var completed=await Until(client,x=>x.State==RecordingState.Completed);
            Assert.Equal(stopped.FrameCount,completed.EncodedFrames);
            var times=await Task.Run(()=>RecordingMp4Tests.Reader.EncodedTimes(Path.Combine(root,stopped.JobId!.Value.ToString("N"),"recording.mp4"),stopped.FrameCount));
            Assert.Equal(stopped.FrameCount,times.Length);
        }
        finally{timer.Stop();fixture.Close();}
    });

    [Fact]
    public Task LockedManifestStopsRecordingWithoutLosingConfirmedFrames() => OnSta(async () =>
    {
        using var directory=new TestDirectory();string root=Path.Combine(directory.Path,"jobs");var fixture=Fixture();fixture.Show();
        try
        {
            await Task.Delay(200);await using var client=await RecordingWorkerClient.ConnectAsync(root);
            await client.SendAsync(new(RecordingOperation.Start,Target(fixture),new(10,1280,false)));
            var before=await Until(client,x=>x.FrameCount>=3);
            string path=Path.Combine(root,before.JobId!.Value.ToString("N"),"manifest.json");
            using(var locked=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var timer=Stopwatch.StartNew();RecordingStatus failed;
                do{await Task.Delay(40);failed=await client.SendAsync(new(RecordingOperation.Status));}while(failed.State!=RecordingState.Failed&&timer.Elapsed<TimeSpan.FromSeconds(5));
                Assert.Equal(RecordingState.Failed,failed.State);Assert.Contains(failed.ErrorCode,new[]{"STORAGE_IO","STORAGE_ACCESS"});
            }
            await WaitForLeaseReleaseAsync(root, before.JobId!.Value);
            Assert.True(RecordingJournal.Recover(root,before.JobId.Value).Frames.Count>=before.FrameCount);
            Assert.True(await WorkerClient.Gate.WaitAsync(0));WorkerClient.Gate.Release();
        }
        finally{fixture.Close();}
    });

    [Fact]
    public async Task InvalidManifestAndInterruptedDeletionRemainVisibleForExplicitCleanup()
    {
        CancellationToken token=TestContext.Current.CancellationToken;
        using var directory=new TestDirectory();string root=Path.Combine(directory.Path,"jobs");
        Guid id;string job;
        using(var writer=RecordingJournal.Start(root,2,2)){id=writer.Id;job=writer.JobDirectory;}
        File.WriteAllText(Path.Combine(job,"manifest.json"),"{broken");
        await using var client=await RecordingWorkerClient.ConnectAsync(root,token);
        var list=await client.SendAsync(new(RecordingOperation.List),token);
        Assert.True(list.Success);Assert.Equal("INVALID_MANIFEST",Assert.Single(list.Jobs!).Warning);
        using(var locked=new FileStream(Path.Combine(job,"manifest.json"),FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            var denied=await client.SendAsync(new(RecordingOperation.Discard,JobId:id),token);Assert.False(denied.Success);
            list=await client.SendAsync(new(RecordingOperation.List),token);Assert.True(list.Success);Assert.Equal("DISCARD_INCOMPLETE",Assert.Single(list.Jobs!).Warning);
        }
        Assert.True((await client.SendAsync(new(RecordingOperation.Discard,JobId:id),token)).Success);Assert.False(Directory.Exists(job));
    }

    [Fact]
    public void SaveExportPreservesExistingDestinationAndSourceWhenDestinationIsLocked()
    {
        using var directory=new TestDirectory();string source=Path.Combine(directory.Path,"recording.mp4"),destination=Path.Combine(directory.Path,"saved.mp4");
        File.WriteAllBytes(source,[10,20,30]);File.WriteAllBytes(destination,[1,2,3]);
        using(var locked=new FileStream(destination,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            Exception? error=Record.Exception(()=>RecordingWindow.SaveExport(source,destination));
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        Assert.Equal(new byte[]{1,2,3},File.ReadAllBytes(destination));Assert.Equal(new byte[]{10,20,30},File.ReadAllBytes(source));
        Assert.Empty(Directory.GetFiles(directory.Path,"*.tmp"));
        RecordingWindow.SaveExport(source,destination);Assert.Equal(File.ReadAllBytes(source),File.ReadAllBytes(destination));
    }

    [Fact]
    public Task RegionRecordingCropsTheMonitorToTheSelectedOwnedPixels() => OnSta(async () =>
    {
        using var directory=new TestDirectory();string root=Path.Combine(directory.Path,"jobs");var fixture=Fixture();fixture.Topmost=true;fixture.Show();
        try
        {
            await Task.Delay(300);var target=RecordingTargetFactory.Create(new SnapFusion.Core.Geometry.PixelRect(80,80,128,80),false);
            await using var client=await RecordingWorkerClient.ConnectAsync(root);
            Assert.True((await client.SendAsync(new(RecordingOperation.Start,target,new(5,1280,false)))).Success);
            var state=await Until(client,x=>x.FrameCount>=2);await client.SendAsync(new(RecordingOperation.Stop));
            var recovered=RecordingJournal.Recover(root,state.JobId!.Value);Assert.Equal(128,recovered.Width);Assert.Equal(80,recovered.Height);
            using var stream=File.OpenRead(recovered.Frames[0].Path);var decoder=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
            AssertColor(decoder.Frames[0],220,40,60,0);
            Assert.NotNull(state.PreviewBgra32);Assert.InRange(state.PreviewWidth,2,128);Assert.InRange(state.PreviewHeight,2,72);
        }
        finally{fixture.Close();}
    });

    [Fact]
    public Task ResizedWindowStopsAndKeepsItsConfirmedFrames() => OnSta(async () =>
    {
        using var directory=new TestDirectory();string root=Path.Combine(directory.Path,"jobs");var fixture=Fixture();fixture.Show();
        try
        {
            await Task.Delay(200);await using var client=await RecordingWorkerClient.ConnectAsync(root);
            await client.SendAsync(new(RecordingOperation.Start,Target(fixture),new(10,1280,false)));
            var before=await Until(client,x=>x.FrameCount>=3);fixture.Width=300;
            var timeout=Stopwatch.StartNew();RecordingStatus state;
            do{await Task.Delay(50);state=await client.SendAsync(new(RecordingOperation.Status));}while(state.State!=RecordingState.Failed&&timeout.Elapsed<TimeSpan.FromSeconds(5));
            Assert.Equal(RecordingState.Failed,state.State);await WaitForLeaseReleaseAsync(root,before.JobId!.Value);Assert.True(RecordingJournal.Recover(root,before.JobId!.Value).Frames.Count>=before.FrameCount);
            Assert.True(await WorkerClient.Gate.WaitAsync(0));WorkerClient.Gate.Release();
        }
        finally{fixture.Close();}
    });

    [Fact]
    public async Task CancelEncodingRetainsFramesAndAllowsARealRetry()
    {
        CancellationToken token=TestContext.Current.CancellationToken;
        using var directory=new TestDirectory();string root=Path.Combine(directory.Path,"jobs");
        Guid id=await Task.Run(()=>
        {
            byte[] pixels=new byte[640*360*4];for(int i=0;i<pixels.Length;i+=4){pixels[i]=50;pixels[i+1]=100;pixels[i+2]=200;pixels[i+3]=255;}
            byte[] png=SnapFusion.Recording.Png.WicPngCodec.EncodeBgra(640,360,pixels);
            using var journal=RecordingJournal.Start(root,640,360,10);for(int i=0;i<50;i++)journal.AppendPng(png,i*1_000_000L);journal.Stop(50_000_000);return journal.Id;
        },TestContext.Current.CancellationToken);
        await using var client=await RecordingWorkerClient.ConnectAsync(root,token);
        Assert.True((await client.SendAsync(new(RecordingOperation.Encode,JobId:id,Format:RecordingFormat.Mp4),token)).Success);
        var canceled=await client.SendAsync(new(RecordingOperation.CancelEncoding),token);Assert.True(canceled.Success,canceled.ErrorCode);Assert.Equal(RecordingState.Recorded,canceled.State);
        var timer=Stopwatch.StartNew();bool active;
        do{var list=await client.SendAsync(new(RecordingOperation.List),token);active=list.Jobs!.Single(x=>x.Id==id).Active;if(active)await Task.Delay(30,token);}while(active&&timer.Elapsed<TimeSpan.FromSeconds(5));
        Assert.False(active);Assert.Equal(50,RecordingJournal.Recover(root,id,cancellationToken:token).Frames.Count);
        Assert.Empty(Directory.GetFiles(Path.Combine(root,id.ToString("N")),"*.encoding.tmp"));
        Assert.True((await client.SendAsync(new(RecordingOperation.Encode,JobId:id,Format:RecordingFormat.Gif),token)).Success);
        var completed=await Until(client,x=>x.State==RecordingState.Completed);Assert.Equal(50,completed.EncodedFrames);
        Assert.True((await client.SendAsync(new(RecordingOperation.Discard,JobId:id),token)).Success);
    }

    [Fact]
    public Task RealWindowPauseResumeGifAndMp4UseCommittedCaptureFrames() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        var fixture = Fixture(); fixture.Show();
        try
        {
            await Task.Delay(250);
            await using var client = await RecordingWorkerClient.ConnectAsync(root);
            Assert.False(Directory.Exists(root));
            Assert.True((await client.SendAsync(new(RecordingOperation.Start, Target(fixture), new(10, 1280, false)))).Success);
            var running = await Until(client, x => x.FrameCount >= 3);
            var pause = await client.SendAsync(new(RecordingOperation.Pause)); Assert.Equal(RecordingState.Paused, pause.State);
            await Task.Delay(650);
            var held = await client.SendAsync(new(RecordingOperation.Status));
            Assert.Equal(pause.DurationTicks, held.DurationTicks); Assert.Equal(pause.FrameCount, held.FrameCount);
            fixture.Background = new SolidColorBrush(Color.FromRgb(30,190,70));
            Assert.Equal(RecordingState.Recording, (await client.SendAsync(new(RecordingOperation.Resume))).State);
            await Until(client, x => x.FrameCount >= running.FrameCount + 3);
            var stopped = await client.SendAsync(new(RecordingOperation.Stop));
            Assert.True(stopped.Success, stopped.ErrorCode); Assert.Equal(RecordingState.Recorded, stopped.State);
            Assert.InRange(stopped.DurationTicks, 1, 3 * TimeSpan.TicksPerSecond);
            var recovery = RecordingJournal.Recover(root, stopped.JobId!.Value);
            Assert.True(recovery.Stopped); Assert.Equal(stopped.FrameCount, recovery.Frames.Count);
            Assert.Equal(stopped.DurationTicks, recovery.DurationTicks);
            using (var firstPng = File.OpenRead(recovery.Frames[0].Path))
            {
                var decodedPng = new PngBitmapDecoder(firstPng,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                AssertColor(decodedPng.Frames[0],220,40,60,0);
            }
            var encoding = await client.SendAsync(new(RecordingOperation.Encode, JobId: stopped.JobId, Format: RecordingFormat.Gif));
            Assert.True(encoding.Success, encoding.ErrorCode);
            var gif = await Until(client, x => x.State == RecordingState.Completed);
            string gifPath = Path.Combine(root, gif.JobId!.Value.ToString("N"), gif.OutputFile!);
            using (var input = File.OpenRead(gifPath))
            {
                var decoder = new GifBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Assert.Equal(recovery.Frames.Count, decoder.Frames.Count);
                Assert.Equal(320, decoder.Frames[0].PixelWidth); Assert.Equal(200, decoder.Frames[0].PixelHeight);
                AssertColor(decoder.Frames[0], 220, 40, 60, 43); AssertColor(decoder.Frames[^1], 30, 190, 70, 43);
                long cs = decoder.Frames.Sum(x => Convert.ToInt64(((BitmapMetadata)x.Metadata).GetQuery("/grctlext/Delay")));
                Assert.InRange(Math.Abs(cs * 100_000 - stopped.DurationTicks), 0, 100_000);
            }
            Assert.True((await client.SendAsync(new(RecordingOperation.Encode, JobId: stopped.JobId, Format: RecordingFormat.Mp4))).Success);
            var mp4 = await Until(client, x => x.State == RecordingState.Completed);
            string mp4Path = Path.Combine(root, mp4.JobId!.Value.ToString("N"), mp4.OutputFile!);
            await Task.Run(() =>
            {
                var decoded = RecordingMp4Tests.Reader.Read(mp4Path);
                Assert.Equal(recovery.Frames.Count, decoded.Frames.Count);
                long quantum=TimeSpan.TicksPerSecond/RecordingMp4Tests.Reader.TrackTimeScale(mp4Path);
                Assert.InRange(quantum,1,1000);
                for(int i=0;i<decoded.Frames.Count;i++)Assert.InRange(Math.Abs(recovery.Frames[i].TimestampTicks-decoded.Frames[i].Time),0,quantum);
                Assert.InRange(Math.Abs(recovery.DurationTicks-decoded.Duration),0,2*quantum);
            });
            var discarded = await client.SendAsync(new(RecordingOperation.Discard, JobId: stopped.JobId));
            Assert.True(discarded.Success); Assert.Null(discarded.PreviewBgra32); Assert.Equal(0, discarded.FrameCount);
            Assert.False(Directory.Exists(Path.Combine(root, stopped.JobId.Value.ToString("N"))));
        }
        finally { fixture.Close(); }
    });

    [Fact]
    public Task KilledWorkerReleasesCoreGateAndRecoversCommittedFrames() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        var fixture = Fixture(); fixture.Show();
        try
        {
            await Task.Delay(200); Guid id; int count;
            await using (var client = await RecordingWorkerClient.ConnectAsync(root))
            {
                await client.SendAsync(new(RecordingOperation.Start, Target(fixture), new(10,1280,false)));
                var state = await Until(client, x => x.FrameCount >= 4); id = state.JobId!.Value; count = state.FrameCount;
                using var process = Process.GetProcessById(client.ActiveProcessId!.Value); process.Kill(); await process.WaitForExitAsync(TestContext.Current.CancellationToken);
                await Assert.ThrowsAsync<IOException>(() => client.SendAsync(new(RecordingOperation.Status), TestContext.Current.CancellationToken));
            }
            Assert.True(await WorkerClient.Gate.WaitAsync(0)); WorkerClient.Gate.Release();
            await WaitForLeaseReleaseAsync(root, id);
            var recovered = RecordingJournal.Recover(root, id); Assert.True(recovered.Frames.Count >= count); Assert.False(recovered.Stopped);
            await using var next = await RecordingWorkerClient.ConnectAsync(root);
            var list = await next.SendAsync(new(RecordingOperation.List)); Assert.Contains(list.Jobs!, x => x.Id == id && !x.Active);
            await next.SendAsync(new(RecordingOperation.Encode, JobId: id, Format: RecordingFormat.Gif));
            var finished = await Until(next, x => x.State == RecordingState.Completed);
            Assert.Equal("INTERRUPTED_LAST_DURATION_ESTIMATED", finished.ErrorCode);
            await next.SendAsync(new(RecordingOperation.Discard, JobId: id));
        }
        finally { fixture.Close(); }
    });

    [Fact]
    public Task RealControlsPauseForCoreCaptureAndClosePreservesStoppedJob() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        var fixture = Fixture(); fixture.Show();
        RecordingWindow? controls = null;
        try
        {
            await Task.Delay(200); controls = new(root, Target(fixture)) { Left = 650, Top = 100 };
            controls.Show(); await controls.PendingOperation;
            await Click(controls, "开始录制");
            var timeout = Stopwatch.StartNew();
            while (controls.CurrentStatus.FrameCount < 2 && timeout.Elapsed < TimeSpan.FromSeconds(8)) await Task.Delay(100);
            Assert.True(controls.CurrentStatus.FrameCount >= 2, controls.CurrentStatus.ErrorCode);
            await controls.SuspendForCoreCaptureAsync(); Assert.False(controls.IsVisible);
            Assert.Equal(RecordingState.Paused, controls.CurrentStatus.State);
            controls.ResumeAfterCoreCapture(); Assert.True(controls.IsVisible); Assert.Equal(RecordingState.Paused, controls.CurrentStatus.State);
            Guid id = controls.CurrentStatus.JobId!.Value;
            controls.Close(); await controls.CleanupTask; Assert.False(controls.IsVisible);
            var recovered = RecordingJournal.Recover(root, id); Assert.True(recovered.Stopped); Assert.True(recovered.Frames.Count >= 2);
            Assert.True(await WorkerClient.Gate.WaitAsync(0)); WorkerClient.Gate.Release();
        }
        finally { if (controls is not null) { controls.Close(); await controls.CleanupTask; } fixture.Close(); }
    });

    [Fact]
    public Task PauseAndStopBeforeFirstFrameDoNotLeaveAnActiveLease() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        var fixture = Fixture(); fixture.Show();
        try
        {
            await using var client = await RecordingWorkerClient.ConnectAsync(root);
            var start = await client.SendAsync(new(RecordingOperation.Start, Target(fixture), new(5,1280,false))); Assert.True(start.Success, start.ErrorCode);
            Assert.True((await client.SendAsync(new(RecordingOperation.Pause))).Success);
            Assert.True((await client.SendAsync(new(RecordingOperation.Stop))).Success);
            var list = await client.SendAsync(new(RecordingOperation.List)); Assert.All(list.Jobs!, x => Assert.False(x.Active));
            Assert.True((await client.SendAsync(new(RecordingOperation.Discard, JobId: start.JobId))).Success);
        }
        finally { fixture.Close(); }
    });

    // Supply the final position before Show: its deferred Loaded placement must
    // never move a stationary-cursor fixture back to the generic (60,60) origin.
    private static Window FixtureAtCursor(CursorState cursor) =>
        Fixture(new PixelRect(cursor.Position.X - 160, cursor.Position.Y - 100, 320, 200));

    private static Window Fixture(PixelRect? physicalBounds = null)
    {
        PixelRect desired = physicalBounds ?? new PixelRect(60, 60, 320, 200);
        var window = new Window { Title = "SnapFusion owned recording test", Width = 320, Height = 200, Left = desired.X, Top = desired.Y, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, Background = new SolidColorBrush(Color.FromRgb(220,40,60)) };
        // Control only our test source's renderer. The capture worker still uses native D3D/WGC.
        window.SourceInitialized += (_, _) =>
        {
            // The physical target is captured by the factory, before WPF can constrain an
            // oversized initial DIP window to the monitor's logical maximum dimensions.
            ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        };
        window.Loaded += (_, _) => PlaceRecordingFixture(window, desired);
        return window;
    }

    private static void PlaceRecordingFixture(Window window, PixelRect bounds)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        Assert.True(RecordingSetWindowPos(hwnd, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0014));
        double scale = RecordingGetDpiForWindow(hwnd) / 96d;
        Assert.True(scale > 0);
        window.Width = bounds.Width / scale; window.Height = bounds.Height / scale;
        Assert.True(RecordingSetWindowPos(hwnd, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0014));
        Assert.Equal(bounds, ScrollNative.WindowBounds(hwnd));
    }

    private static RecordingTarget Target(Window window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        PixelRect bounds = ScrollNative.WindowBounds(hwnd);
        return new(RecordingTargetKind.Window, hwnd, (uint)Environment.ProcessId, bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }
    private static async Task<RecordingStatus> Until(RecordingWorkerClient client, Func<RecordingStatus,bool> condition)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(12))
        {
            var state = await client.SendAsync(new(RecordingOperation.Status));
            Assert.True(state.Success, state.ErrorCode); Assert.NotEqual(RecordingState.Failed,state.State);
            if (condition(state)) return state;
            await Task.Delay(40);
        }
        throw new TimeoutException("Recording fixture did not reach requested state.");
    }
    private static void AssertColor(BitmapSource image, int r, int g, int b, int tolerance)
    {
        var converted = new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0); byte[] pixel = new byte[4];
        converted.CopyPixels(new Int32Rect(image.PixelWidth/2,image.PixelHeight/2,1,1),pixel,4,0);
        Assert.True(Math.Abs(pixel[0]-b)<=tolerance && Math.Abs(pixel[1]-g)<=tolerance && Math.Abs(pixel[2]-r)<=tolerance,
            $"Expected RGB({r},{g},{b}), actual RGBA({pixel[2]},{pixel[1]},{pixel[0]},{pixel[3]}), tolerance {tolerance}");
    }
    private static async Task Click(RecordingWindow window, string label)
    { var button=Descendants(window).OfType<Button>().Single(x=>Equals(x.Content,label)); Assert.True(button.IsEnabled); button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await window.PendingOperation; }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    { for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var next in Descendants(child))yield return next;} }
    private static async Task OnSta(Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint old=SetThreadDpiAwarenessContext(-4); var dispatcher=Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () => { try { await action(); completion.TrySetResult(); } catch(Exception ex){completion.TrySetException(ex);} finally{dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);} }));
            Dispatcher.Run();SetThreadDpiAwarenessContext(old);
        }){IsBackground=true}; thread.SetApartmentState(ApartmentState.STA);thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(60),TestContext.Current.CancellationToken);
    }
    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; }=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"SnapFusion-recording-test-"+Guid.NewGuid().ToString("N"));
        public TestDirectory(){Directory.CreateDirectory(Path);}
        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
            catch (IOException error) { RecordingLeaseDiagnostics.Log(Path, "cleanup-failure", error); throw; }
        }
    }
    [DllImport("user32.dll")]private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll", EntryPoint = "SetWindowPos", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RecordingSetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetDpiForWindow")] private static extern uint RecordingGetDpiForWindow(nint hwnd);
}
