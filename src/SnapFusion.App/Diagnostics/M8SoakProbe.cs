using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App.Diagnostics;

/// <summary>Opt-in metadata-only soak of owned windows and synthetic pixels; never reads the desktop/clipboard.</summary>
public static class M8SoakProbe
{
    public static async Task<int> RunAsync(string directory,int seconds=28800)
    {
        if(seconds is <6 or >28800)throw new ArgumentOutOfRangeException(nameof(seconds));
        if(Directory.Exists(directory)&&Directory.EnumerateFileSystemEntries(directory).Any())throw new IOException("SOAK_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        string data=Path.Combine(directory,"isolated-app");
        new AppSettingsStore(Path.Combine(data,"config.json")).Save(new AppSettings{
            CaptureHotkeyEnabled=false,PinVisibilityHotkeyEnabled=false,PinTopmostHotkeyEnabled=false,PinRecoverHotkeyEnabled=false});
        using var stop=new CancellationTokenSource();
        using var process=Process.GetCurrentProcess();
        using var pins=new PinManager();
        using var worker=new WorkerClient();
        var workbench=new WorkbenchWindow(false,data){ShowActivated=false};
        var status=new TextBlock{Text="正在测量空闲工作台…",TextWrapping=TextWrapping.Wrap,Margin=new(12)};
        var cancel=new Button{Content="停止测试并保留部分报告",Margin=new(12),MinHeight=36};
        var panel=new StackPanel();panel.Children.Add(status);panel.Children.Add(cancel);
        var controller=new Window{Title="SnapFusion 稳定性测试",Content=panel,Width=360,Height=160,ShowActivated=false};
        cancel.Click+=(_,_)=>stop.Cancel();controller.Closed+=(_,_)=>stop.Cancel();
        var run=Stopwatch.StartNew();var load=new Stopwatch();
        DateTimeOffset started=DateTimeOffset.UtcNow;DateTimeOffset? loadStarted=null;
        int cycles=0,workerRuns=0;double maximumGap=0,lastCycle=0;
        string phase="idle",outcome="running";string? failure=null;
        Resource? idle=null,initialLoad=null,last=null,afterClose=null;
        long peakPrivate=0,peakWorkingSet=0;uint peakGdi=0,peakUser=0;int peakHandles=0;
        var operations=new List<double>();bool allWindowsReleased=false;
        try
        {
            workbench.Show();await workbench.PersistenceReady;
            await Task.Delay(seconds<60?1000:60000,stop.Token);
            idle=ReadResources(process);workbench.Hide();controller.Show();
            var area=new DisplayGeometryService().GetDisplays()[0].WorkingArea;
            for(int i=0;i<20;i++)AddPin(i);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            initialLoad=ReadResources(process);loadStarted=DateTimeOffset.UtcNow;load.Start();phase="load";
            Publish();
            using var samples=new StreamWriter(Path.Combine(directory,"samples.jsonl"),append:false){AutoFlush=true};
            while(load.Elapsed.TotalSeconds<seconds)
            {
                stop.Token.ThrowIfCancellationRequested();
                if(File.Exists(Path.Combine(directory,"STOP")))throw new OperationCanceledException();
                double now=load.Elapsed.TotalSeconds;maximumGap=Math.Max(maximumGap,now-lastCycle);lastCycle=now;
                var action=Stopwatch.StartNew();
                foreach(var pin in pins.Windows)
                {
                    pin.SetZoom(cycles%2==0?.75:1);pin.SetOpacity(cycles%2==0?.75:1);
                    if(cycles%6==0){pin.Rotate90();pin.Mirror();}
                }
                if(cycles%6==0)
                {
                    nint old=pins.Windows[0].WindowHandle;pins.Windows[0].Close();
                    if(IsWindow(old))throw new InvalidOperationException("SOAK_PIN_NOT_RELEASED");
                    AddPin(cycles/6%20);
                    byte[] pair=new byte[128*96*8];
                    var result=await worker.RunAsync(new(WorkerOperation.Compare,128,96,SecondWidth:128,SecondHeight:96,Comparison:new()),pair,stop.Token);
                    if(!result.Message.Success||result.Message.Comparison?.ChangedPixels!=0)throw new InvalidOperationException("SOAK_WORKER_RESULT");
                    workerRuns++;
                }
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if(pins.Count!=20||pins.Windows.Any(x=>!x.IsVisible||!IsWindow(x.WindowHandle)))throw new InvalidOperationException("SOAK_PIN_COUNT");
                operations.Add(action.Elapsed.TotalMilliseconds);cycles++;
                last=ReadResources(process);peakPrivate=Math.Max(peakPrivate,last.PrivateBytes);peakWorkingSet=Math.Max(peakWorkingSet,last.WorkingSet);
                peakGdi=Math.Max(peakGdi,last.Gdi);peakUser=Math.Max(peakUser,last.User);peakHandles=Math.Max(peakHandles,last.Handles);
                samples.WriteLine(JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,elapsedSeconds=load.Elapsed.TotalSeconds,cycles,workerRuns,actionMs=action.Elapsed.TotalMilliseconds,resources=last}));
                status.Text=$"20张自建贴图 · {load.Elapsed:hh\\:mm\\:ss} / {TimeSpan.FromSeconds(seconds):hh\\:mm\\:ss}\n第{cycles}轮；测试不读取屏幕或剪贴板。";
                Publish();
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(seconds<60?1:10,Math.Max(.01,seconds-load.Elapsed.TotalSeconds))),stop.Token);
            }
            maximumGap=Math.Max(maximumGap,load.Elapsed.TotalSeconds-lastCycle);
            outcome=maximumGap<=120?"passed":"interrupted";
            void AddPin(int index)
            {
                // Distinct images/windows; partially overlapping and non-topmost so other apps can cover them.
                byte[] pixels=new byte[640*360*4];for(int i=0;i<pixels.Length;i+=4){pixels[i]=(byte)(40+index*7);pixels[i+1]=120;pixels[i+2]=210;pixels[i+3]=255;}
                var image=BitmapSource.Create(640,360,96,96,PixelFormats.Bgra32,null,pixels,640*4);image.Freeze();
                var pin=pins.Create(image,new PixelPoint(area.X+20+index%5*35,area.Y+20+index/5*35));pin.Topmost=false;
            }
        }
        catch(OperationCanceledException){outcome="cancelled";}
        catch(Exception error)when(error is not OutOfMemoryException){outcome="failed";failure=error.GetType().Name+":"+error.HResult.ToString("X8");}
        finally
        {
            load.Stop();phase="cleanup";
            var handles=pins.Windows.Select(x=>x.WindowHandle).ToArray();pins.CloseAll();
            await workbench.CloseSessionAsync();controller.Close();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            allWindowsReleased=handles.All(x=>!IsWindow(x));afterClose=ReadResources(process);
            if(!allWindowsReleased){outcome="failed";failure="SOAK_FINAL_WINDOW_RELEASE";}
            phase="finished";Publish();
        }
        return outcome=="passed"?0:1;
        void Publish()
        {
            var report=new{schemaVersion=1,phase,outcome,failure,startedUtc=started,loadStartedUtc=loadStarted,observedUtc=DateTimeOffset.UtcNow,
                requestedSeconds=seconds,elapsedLoadSeconds=load.Elapsed.TotalSeconds,totalSeconds=run.Elapsed.TotalSeconds,
                eightHourEvidence=phase=="finished"&&outcome=="passed"&&seconds>=28800&&load.Elapsed.TotalSeconds>=28800&&maximumGap<=120,
                maximumCycleGapSeconds=maximumGap,cycles,workerRuns,pinCount=pins.Count,sourceWidth=640,sourceHeight=360,
                idle,initialLoad,last,afterClose,peakPrivateBytes=peakPrivate,peakWorkingSet,peakGdi,peakUser,peakHandles,
                actionP95Ms=operations.Count==0?0:operations.Order().ElementAt((int)Math.Ceiling(operations.Count*.95)-1),allWindowsReleased,
                limitations=new[]{"Synthetic API-driven workload; no physical mouse/keyboard or desktop/clipboard capture.","Twenty partly overlapping non-topmost windows; other apps may occlude them.","No eight-hour recording, Win10, mixed DPI, network-disable or power-loss coverage."}};
            string path=Path.Combine(directory,"report.json"),temp=path+".tmp";
            File.WriteAllText(temp,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));File.Move(temp,path,true);
        }
    }
    private static Resource ReadResources(Process process)
    {process.Refresh();return new(process.PrivateMemorySize64,process.WorkingSet64,process.HandleCount,GetGuiResources(process.Handle,0),GetGuiResources(process.Handle,1),process.TotalProcessorTime.TotalMilliseconds);}
    private sealed record Resource(long PrivateBytes,long WorkingSet,int Handles,uint Gdi,uint User,double CpuMilliseconds);
    [DllImport("user32.dll")]private static extern uint GetGuiResources(nint process,uint flag);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool IsWindow(nint handle);
}
