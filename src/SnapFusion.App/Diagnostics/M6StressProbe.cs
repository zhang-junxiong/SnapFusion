using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Pin.Windows;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App.Diagnostics;

/// <summary>Explicit opt-in, owned synthetic source only; measurements do not establish an eight-hour soak.</summary>
public static class M6StressProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var drawing = new Pattern();
        var window = new Window { Title = "SnapFusion owned recording load fixture", Content = drawing,
            Left = 40, Top = 40, Width = 1920, Height = 1080, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true };
        window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        var animation = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        var heartbeat = new List<double>(); var beat = Stopwatch.StartNew();
        animation.Tick += (_, _) => { heartbeat.Add(beat.Elapsed.TotalMilliseconds); beat.Restart(); drawing.Step++; drawing.InvalidateVisual(); };
        var observations = new Dictionary<string,object?>(); string? failure = null;
        using var pins = new PinManager();
        window.Show(); animation.Start();
        try
        {
            await Task.Delay(500);
            byte[] pixels = new byte[240 * 100 * 4];
            for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 80; pixels[i + 1] = 170; pixels[i + 2] = 220; pixels[i + 3] = 255; }
            var bitmap = BitmapSource.Create(240,100,96,96,PixelFormats.Bgra32,null,pixels,960); bitmap.Freeze();
            for (int i=0; i<20; i++) pins.Create(bitmap, new PixelPoint(2050, 40 + (i % 10) * 110));
            var source = window.PointToScreen(new Point(0,0));
            var request = new CaptureRequest(new PixelRect((int)source.X,(int)source.Y,1920,1080));
            var capture = new GdiCaptureProvider();
            var core = new Dictionary<string,object>();
            observations["core"]=core;observations["pinCount"]=pins.Count;
            async Task Sample(string name, int seconds, RecordingWorkerClient? recorder)
            {
                var samples=new List<double>(); long peak=0, mainPeak=0; int handles=0; heartbeat.Clear(); beat.Restart();
                var wall=Stopwatch.StartNew(); using var main=Process.GetCurrentProcess();
                while(wall.Elapsed<TimeSpan.FromSeconds(seconds))
                {
                    var timer=Stopwatch.StartNew(); var image=await capture.CaptureAsync(request); samples.Add(timer.Elapsed.TotalMilliseconds);
                    if(image.Width!=1920||image.Height!=1080)throw new InvalidOperationException("CORE_CAPTURE_SIZE");
                    pins.Windows[samples.Count%pins.Count].Opacity=(samples.Count%2==0?.8:1);
                    main.Refresh();mainPeak=Math.Max(mainPeak,main.WorkingSet64);
                    if(recorder?.ActiveProcessId is int pid) {using var process=Process.GetProcessById(pid);peak=Math.Max(peak,process.WorkingSet64);handles=Math.Max(handles,process.HandleCount);}
                    await Task.Delay(200);
                }
                core[name]=new {count=samples.Count,p50Ms=Percentile(samples,.5),p95Ms=Percentile(samples,.95),maxMs=samples.Max(),
                    heartbeatP95Ms=Percentile(heartbeat,.95),heartbeatMaxMs=heartbeat.DefaultIfEmpty().Max(),mainPeakWorkingSet=mainPeak,workerPeakWorkingSet=peak,workerPeakHandles=handles};
            }
            await Sample("baselineWith20Pins",5,null);
            await using var client=await RecordingWorkerClient.ConnectAsync(Path.Combine(directory,"jobs"));
            var target=new RecordingTarget(RecordingTargetKind.Window,new WindowInteropHelper(window).Handle,(uint)Environment.ProcessId,(int)source.X,(int)source.Y,1920,1080);
            var started=await client.SendAsync(new(RecordingOperation.Start,target,new(30,1920,false)));
            if(!started.Success)throw new InvalidOperationException(started.ErrorCode);
            await Sample("recording1080p30With20Pins",20,client);
            var stopped=await client.SendAsync(new(RecordingOperation.Stop));
            if(!stopped.Success||stopped.FrameCount==0)throw new InvalidOperationException(stopped.ErrorCode);
            observations["recording"]=stopped with {PreviewBgra32=null};
            observations["achievedFps"]=stopped.FrameCount/TimeSpan.FromTicks(stopped.DurationTicks).TotalSeconds;
            var pauseTime=Stopwatch.StartNew();await client.PauseForCoreCaptureAsync();observations["corePauseBarrierMs"]=pauseTime.Elapsed.TotalMilliseconds;
            await client.SendAsync(new(RecordingOperation.Encode,JobId:stopped.JobId,Format:RecordingFormat.Mp4));
            await Sample("encodingWith20Pins",5,client);
            var wait=Stopwatch.StartNew();RecordingStatus encoded;
            do {encoded=await client.SendAsync(new(RecordingOperation.Status));observations["encoded"]=encoded with {PreviewBgra32=null};if(encoded.State==RecordingState.Failed)throw new InvalidOperationException(encoded.ErrorCode);await Task.Delay(100);}
            while(encoded.State!=RecordingState.Completed&&wait.Elapsed<TimeSpan.FromSeconds(90));
            if(encoded.State!=RecordingState.Completed)throw new TimeoutException();
            observations["encoded"]=encoded with {PreviewBgra32=null};observations["core"]=core;observations["pinCount"]=pins.Count;
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){failure=ex.GetType().Name+":"+ex.HResult.ToString("X8");}
        finally {animation.Stop();window.Close();}
        File.WriteAllText(Path.Combine(directory,"report.json"),JsonSerializer.Serialize(new{observations,failure},new JsonSerializerOptions{WriteIndented=true}));
        return failure is null?0:1;
    }
    private static double Percentile(List<double> values,double p)=>values.Count==0?0:values.Order().ElementAt(Math.Min(values.Count-1,(int)Math.Ceiling(values.Count*p)-1));
    private sealed class Pattern : FrameworkElement
    {
        public int Step {get;set;}
        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.White,null,new Rect(0,0,ActualWidth,ActualHeight));
            for(int i=0;i<80;i++)
                dc.DrawRectangle(i%2==0?Brushes.CornflowerBlue:Brushes.DarkOrange,null,new Rect(20+(i%8)*230,20+(i/8)*100,40+(Step+i*7)%160,65));
        }
    }
}
