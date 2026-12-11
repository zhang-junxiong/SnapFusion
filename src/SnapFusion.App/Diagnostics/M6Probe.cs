using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App.Diagnostics;

public static class M6Probe
{
    public static async Task<int> RunAsync(string directory)
    {
        Directory.CreateDirectory(directory); var checks = new Dictionary<string,bool>(); var observations = new Dictionary<string,object?>();
        string root=Path.Combine(directory,"jobs"); string stage="startup"; string? failure=null;
        var fixture=new Window { Title="SnapFusion owned M6 fixture",Width=640,Height=360,Left=60,Top=60,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Topmost=true,ShowInTaskbar=false,Background=new SolidColorBrush(Color.FromRgb(220,40,60)) };
        void Check(string name,bool value){checks[name]=value;if(!value)throw new InvalidOperationException(name);}
        // Deterministic owned source; this does not change rendering or settings of user applications.
        fixture.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(fixture)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        fixture.Show();
        try
        {
            PixelRect fixtureBounds = PlacePhysicalFixture(fixture);
            observations["physical-fixture-bounds"] = fixtureBounds;
            observations["fixture-dpi"] = VisualTreeHelper.GetDpi(fixture).PixelsPerInchX;
            Check("fixture-physical-size", fixtureBounds.Width == 640 && fixtureBounds.Height == 360);
            await Task.Delay(400);
            await using var client=await RecordingWorkerClient.ConnectAsync(root);
            stage="capture";
            var target=new RecordingTarget(RecordingTargetKind.Window,new WindowInteropHelper(fixture).Handle,(uint)Environment.ProcessId,
                fixtureBounds.X,fixtureBounds.Y,fixtureBounds.Width,fixtureBounds.Height);
            var started=await client.SendAsync(new(RecordingOperation.Start,target,new(10,1280,false)));
            Check("start",started.Success);
            var state=await UntilAsync(client,x=>x.FrameCount>=4); Check("real-frames",state.FrameCount>=4);
            var paused=await client.SendAsync(new(RecordingOperation.Pause)); await Task.Delay(600);
            var held=await client.SendAsync(new(RecordingOperation.Status));Check("pause-stops-time-and-frames",paused.DurationTicks==held.DurationTicks&&paused.FrameCount==held.FrameCount);
            fixture.Background=new SolidColorBrush(Color.FromRgb(30,190,70));
            await client.SendAsync(new(RecordingOperation.Resume)); state=await UntilAsync(client,x=>x.FrameCount>=held.FrameCount+4);
            state=await client.SendAsync(new(RecordingOperation.Stop));Check("stop",state.Success&&state.State==RecordingState.Recorded);
            // Reports contain measurements only. The preview remains transient IPC/UI data.
            observations["recording"]=state with { PreviewBgra32 = null };
            Check("recording-physical-size", state.Width == fixtureBounds.Width && state.Height == fixtureBounds.Height);
            var paths=Directory.GetFiles(Path.Combine(root,state.JobId!.Value.ToString("N"),"frames"),"*.png").Order().ToArray();
            var colors=paths.Select(path=>ReadColor(path)).ToArray();observations["frame-colors"]=colors;
            Check("first-frame-color",colors[0].SequenceEqual(new byte[]{220,40,60,255}));
            Check("last-frame-color",colors[^1].SequenceEqual(new byte[]{30,190,70,255}));
            stage="gif";await client.SendAsync(new(RecordingOperation.Encode,JobId:state.JobId,Format:RecordingFormat.Gif));
            var gif=await UntilAsync(client,x=>x.State==RecordingState.Completed);Check("gif-completed",gif.OutputFile=="recording.gif");
            using(var file=File.OpenRead(Path.Combine(root,state.JobId.Value.ToString("N"),gif.OutputFile!)))
            {
                var decoder=new GifBitmapDecoder(file,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                observations["gif-frames"] = decoder.Frames.Select(frame => new { frame.PixelWidth, frame.PixelHeight }).ToArray();
                Check("gif-decoded",decoder.Frames.Count==state.FrameCount &&
                    decoder.Frames.All(frame => frame.PixelWidth==state.Width && frame.PixelHeight==state.Height));
            }
            stage="mp4";await client.SendAsync(new(RecordingOperation.Encode,JobId:state.JobId,Format:RecordingFormat.Mp4));
            var mp4=await UntilAsync(client,x=>x.State==RecordingState.Completed);Check("mp4-completed",mp4.OutputFile=="recording.mp4");
            using(var file=File.OpenRead(Path.Combine(root,state.JobId.Value.ToString("N"),mp4.OutputFile!)))
            {byte[] header=new byte[8];file.ReadExactly(header);Check("mp4-container",header.AsSpan(4).SequenceEqual("ftyp"u8));}
            stage="controls";
            var controls=new RecordingWindow(root,target){Left=800,Top=60,Topmost=true};
            try
            {
                controls.Show();await controls.PendingOperation;await Task.Delay(500);
                Descendants(controls).OfType<ListBox>().Single().SelectedIndex=0;
                var buttons=Descendants(controls).OfType<Button>().ToArray();
                buttons.Single(x=>Equals(x.Content,"导出 GIF")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await controls.PendingOperation;
                var save=buttons.Single(x=>Equals(x.Content,"另存为…"));var wait=Stopwatch.StartNew();
                while(!save.IsEnabled&&wait.Elapsed<TimeSpan.FromSeconds(15))await Task.Delay(100);
                Check("recovery-ui-gif",save.IsEnabled);await Task.Delay(150);
                var content=(FrameworkElement)controls.Content;var origin=content.PointToScreen(new Point(0,0));var dpi=VisualTreeHelper.GetDpi(content);
                var capture=await new GdiCaptureProvider().CaptureAsync(new CaptureRequest(new PixelRect((int)origin.X,(int)origin.Y,(int)(content.ActualWidth*dpi.DpiScaleX),(int)(content.ActualHeight*dpi.DpiScaleY))));
                ImageTransfer.Save(ImageTransfer.ToBitmap(capture),Path.Combine(directory,"recording-controls-screen.png"));
            }
            finally {controls.Close();await controls.CleanupTask;}
            stage="core-capture-priority";
            await using var priorityClient=await RecordingWorkerClient.ConnectAsync(root);
            await priorityClient.SendAsync(new(RecordingOperation.Start,target,new(10,1280,false)));
            var committed=await UntilAsync(priorityClient,x=>x.FrameCount>=2);
            using var priorityProcess=Process.GetProcessById(priorityClient.ActiveProcessId!.Value);
            var exchange=(SemaphoreSlim)typeof(RecordingWorkerClient).GetField("exchange",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(priorityClient)!;
            await exchange.WaitAsync();
            try
            {
                var queued=priorityClient.SendAsync(new(RecordingOperation.Status));
                var deadline=Stopwatch.StartNew();await priorityClient.PauseForCoreCaptureAsync().WaitAsync(TimeSpan.FromSeconds(2));
                observations["core-pause-deadline-ms"]=deadline.Elapsed.TotalMilliseconds;
                Check("core-pause-bounded-while-queue-blocked",deadline.Elapsed<TimeSpan.FromSeconds(1));
                Check("core-pause-publishes-terminal-failure",priorityClient.Status is {Success:false,State:RecordingState.Failed,ErrorCode:"WORKER_INTERRUPTED"});
                bool canceled=false;try{await queued.WaitAsync(TimeSpan.FromSeconds(1));}catch(OperationCanceledException){canceled=true;}
                Check("core-pause-cancels-queued-command",canceled);
            }
            finally{exchange.Release();}
            await priorityProcess.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
            await using var recoveryClient=await RecordingWorkerClient.ConnectAsync(root);
            var recoveredList=await recoveryClient.SendAsync(new(RecordingOperation.List));
            var recovered=recoveredList.Jobs!.Single(x=>x.Id==committed.JobId);
            Check("core-pause-preserves-committed-frames",recovered.FrameCount>=committed.FrameCount);
            bool available=await WorkerClient.Gate.WaitAsync(0);if(available)WorkerClient.Gate.Release();
            Check("core-pause-releases-advanced-gate",available);
            GetWindowThreadProcessId(WindowFromPoint(new NativePoint(380,240)),out uint previousOwner);
            observations["before-core-source-hit-process"]=previousOwner;
            // Place only this generated source away from the upper-left concurrent soak fixtures.
            // Activation/topmost requests alone do not prove that a desktop sample belongs to this window.
            nint fixtureHandle=new WindowInteropHelper(fixture).Handle;
            var area=new DisplayGeometryService().GetDisplays().Single(x=>x.IsPrimary).WorkingArea;
            if(!GetWindowRect(fixtureHandle,out var beforeMove))throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            int physicalWidth=beforeMove.Right-beforeMove.Left,physicalHeight=beforeMove.Bottom-beforeMove.Top;
            // Re-raise only our generated source after the recovery controls close.
            if(!SetWindowPos(fixtureHandle,new nint(-1),Math.Max(area.X,area.Right-physicalWidth-20),Math.Max(area.Y,area.Bottom-physicalHeight-20),0,0,0x11))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            await Task.Delay(200);
            if(!GetWindowRect(fixtureHandle,out var nativeBounds))throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            var sample=new PixelPoint((nativeBounds.Left+nativeBounds.Right)/2,(nativeBounds.Top+nativeBounds.Bottom)/2);
            observations["core-source-state-at-sample"]=new { fixture.IsVisible, fixture.WindowState, fixture.Topmost, NativeVisible=IsWindowVisible(fixtureHandle) };
            GetWindowThreadProcessId(WindowFromPoint(new NativePoint(sample.X,sample.Y)),out uint sampleOwner);
            observations["core-sample-hit-process"]=sampleOwner;
            Check("core-source-is-visible-at-sample",sampleOwner==Environment.ProcessId);
            var captureBounds=new PixelRect(nativeBounds.Left,nativeBounds.Top,nativeBounds.Right-nativeBounds.Left,nativeBounds.Bottom-nativeBounds.Top);
            observations["core-source-bounds"]=captureBounds;
            var afterFailure=await new GdiCaptureProvider().CaptureAsync(new CaptureRequest(captureBounds));
            var observedPixel=afterFailure.GetPixel(sample);observations["core-capture-pixel"]=observedPixel;
            Check("core-capture-survives-recording-interruption",observedPixel==new PixelColor(30,190,70,255));
            Check("new-worker-lists-interrupted-job",recoveredList.Jobs!.Any(x=>x.Id==committed.JobId&&!x.Active));
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){failure=ex.GetType().Name+":"+ex.HResult.ToString("X8");}
        finally{fixture.Close();}
        File.WriteAllText(Path.Combine(directory,"report.json"),JsonSerializer.Serialize(new{checks,observations,stage,failure},new JsonSerializerOptions{WriteIndented=true}));
        return failure is null&&checks.Values.All(x=>x)?0:1;
    }

    // The probe's 640x360 oracle describes physical pixels. WPF Width/Height are DIP,
    // so a 640-DIP fixture becomes 1280 pixels wide at 200% and invalidates that oracle.
    internal static PixelRect PlacePhysicalFixture(Window fixture)
    {
        nint handle = new WindowInteropHelper(fixture).Handle;
        if (handle == 0) throw new InvalidOperationException("M6_FIXTURE_NOT_SHOWN");
        PixelRect area = new DisplayGeometryService().GetDisplays().Single(display => display.IsPrimary).WorkingArea;
        var desired = new PixelRect(Math.Max(area.X, Math.Min(area.X + 60, area.Right - 640)),
            Math.Max(area.Y, Math.Min(area.Y + 60, area.Bottom - 360)), 640, 360);
        // A native move may change the monitor DPI. Re-read the observed DPI before the final
        // sizing pass, then verify the HWND rather than trusting the requested logical size.
        for (int pass = 0; pass < 2; pass++)
        {
            DpiScale dpi = VisualTreeHelper.GetDpi(fixture);
            fixture.Width = desired.Width / dpi.DpiScaleX;
            fixture.Height = desired.Height / dpi.DpiScaleY;
            fixture.UpdateLayout();
            if (!SetWindowPos(handle, 0, desired.X, desired.Y, desired.Width, desired.Height, 0x0014))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        }
        if (!GetWindowRect(handle, out var bounds)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        return PixelRect.FromEdges(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
    }
    private static async Task<RecordingStatus> UntilAsync(RecordingWorkerClient client,Func<RecordingStatus,bool> predicate)
    {
        var timeout=Stopwatch.StartNew();while(timeout.Elapsed<TimeSpan.FromSeconds(15))
        {var state=await client.SendAsync(new(RecordingOperation.Status));if(!state.Success||state.State==RecordingState.Failed)throw new InvalidOperationException(state.ErrorCode);if(predicate(state))return state;await Task.Delay(50);}
        throw new TimeoutException();
    }
    private static byte[] ReadColor(string path)
    {
        using var input=File.OpenRead(path);var decoder=new PngBitmapDecoder(input,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
        var bitmap=new FormatConvertedBitmap(decoder.Frames[0],PixelFormats.Bgra32,null,0);byte[] pixel=new byte[4];bitmap.CopyPixels(new Int32Rect(bitmap.PixelWidth/2,bitmap.PixelHeight/2,1,1),pixel,4,0);return[pixel[2],pixel[1],pixel[0],pixel[3]];
    }
    [StructLayout(LayoutKind.Sequential)] private readonly record struct NativePoint(int X,int Y);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint processId);
    [StructLayout(LayoutKind.Sequential)] private struct NativeRectangle { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll",SetLastError=true)] private static extern bool GetWindowRect(nint window,out NativeRectangle rectangle);
    [DllImport("user32.dll",SetLastError=true)] private static extern bool SetWindowPos(nint window,nint after,int x,int y,int width,int height,uint flags);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var next in Descendants(child))yield return next;}}
}
