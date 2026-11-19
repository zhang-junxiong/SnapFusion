using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.Core.Geometry;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App.Diagnostics;

/// <summary>Owned cross-process window hit testing; no cursor movement, global input or clipboard access.</summary>
public static class PinInteractionProbe
{
    public static async Task<int> RunFixtureAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var text=new TextBox{Text="SnapFusion owned input target",Margin=new(24),VerticalAlignment=VerticalAlignment.Center};
        var window=new Window{Title="SnapFusion 自有贴图命中测试目标",Content=text,Left=80,Top=80,Width=480,Height=320,Topmost=true};
        var closed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed+=(_,_)=>closed.TrySetResult();
        try
        {
            window.Show();window.Activate();text.Focus();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            nint handle=new WindowInteropHelper(window).Handle;
            var origin=((FrameworkElement)window.Content).PointToScreen(new Point(40,40));
            string ready=Path.Combine(directory,"fixture-ready.json");
            File.WriteAllText(ready+".tmp",JsonSerializer.Serialize(new FixtureInfo(handle.ToInt64(),Environment.ProcessId,(int)origin.X,(int)origin.Y)));
            File.Move(ready+".tmp",ready);
            await Task.WhenAny(closed.Task,Task.Delay(TimeSpan.FromSeconds(20)));
        }
        finally{window.Close();}
        return 0;
    }
    public static async Task<int> RunAsync(string directory)
    {
        if(Directory.Exists(directory)&&Directory.EnumerateFileSystemEntries(directory).Any())throw new IOException("PIN_PROBE_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        var checks=new Dictionary<string,bool>();string stage="start-fixture";string? failure=null;nint target=0;
        bool fixtureObtainedForeground=false;
        using var pins=new PinManager();
        var start=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"SnapFusion.exe")){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        start.ArgumentList.Add("--pin-input-fixture");start.ArgumentList.Add(directory);
        using var child=Process.Start(start)??throw new InvalidOperationException("PIN_FIXTURE_PROCESS");
        try
        {
            var ready=Path.Combine(directory,"fixture-ready.json");var timer=Stopwatch.StartNew();
            while(!File.Exists(ready)&&!child.HasExited&&timer.Elapsed<TimeSpan.FromSeconds(5))await Task.Delay(25);
            var info=JsonSerializer.Deserialize<FixtureInfo>(File.ReadAllText(ready))??throw new InvalidDataException();
            target=(nint)info.Handle;GetWindowThreadProcessId(target,out uint owner);
            Check("target-is-owned-separate-process",owner==child.Id&&info.ProcessId==child.Id&&owner!=Environment.ProcessId);
            SetForegroundWindow(target);await Task.Delay(100);
            nint foreground=GetForegroundWindow();fixtureObtainedForeground=foreground==target;
            Check("foreground-baseline-available",foreground!=0);
            var point=new NativePoint(info.X+80,info.Y+50);
            Check("initial-hit-is-owned-target",RootAt(point)==target);
            stage="create-pins";
            byte[] pixels=new byte[160*100*4];for(int i=0;i<pixels.Length;i+=4){pixels[i]=40;pixels[i+1]=160;pixels[i+2]=220;pixels[i+3]=255;}
            var image=BitmapSource.Create(160,100,96,96,PixelFormats.Bgra32,null,pixels,640);image.Freeze();
            for(int i=0;i<20;i++)pins.Create(image,new PixelPoint(info.X,info.Y));
            await Settle();var handles=pins.Windows.Select(x=>x.WindowHandle).ToArray();
            Check("twenty-visible-native-pins",pins.Count==20&&pins.Windows.All(x=>x.IsVisible&&IsWindow(x.WindowHandle)));
            Check("opaque-pin-receives-hit",handles.Contains(RootAt(point)));
            Check("pin-creation-preserves-foreground",GetForegroundWindow()==foreground);
            stage="pass-through";
            foreach(var pin in pins.Windows)pin.SetPassThrough(true);await Settle();
            Check("twenty-pins-hit-through-to-other-process",RootAt(point)==target);
            Check("pass-through-preserves-foreground",GetForegroundWindow()==foreground);
            stage="recover";pins.ExitAllPassThrough();await Settle();
            Check("recovery-restores-pin-hit-target",handles.Contains(RootAt(point))&&pins.Windows.All(x=>!x.IsPassThrough));
            Check("recovery-preserves-foreground",GetForegroundWindow()==foreground);
            foreach(var pin in pins.Windows){pin.SetOpacity(.5);pin.SetZoom(.8);pin.Topmost=false;pin.Topmost=true;}
            await Settle();Check("nonactivating-transforms-preserve-foreground",GetForegroundWindow()==foreground);
            stage="close";pins.CloseAll();await Settle();
            Check("all-pin-native-handles-released",handles.All(x=>!IsWindow(x)));
            Check("closing-restores-owned-target-hit",RootAt(point)==target);
            stage="rotated-horizontal-mirror";
            byte[] labels = [1, 0, 0, 255, 2, 0, 0, 255, 3, 0, 0, 255, 4, 0, 0, 255, 5, 0, 0, 255, 6, 0, 0, 255];
            var labeledImage = BitmapSource.Create(3, 2, 96, 96, PixelFormats.Bgra32, null, labels, 12); labeledImage.Freeze();
            var transformedPin = pins.Create(labeledImage, new PixelPoint(info.X, info.Y));
            foreach (string label in new[] { "顺时针旋转 90°", "水平镜像" })
                transformedPin.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, label))
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var resultImage = transformedPin.GetImage();
            byte[] resultPixels = new byte[24]; resultImage.CopyPixels(resultPixels, resultImage.PixelWidth * 4, 0);
            byte[] expectedPixels = [1, 0, 0, 255, 4, 0, 0, 255, 2, 0, 0, 255, 5, 0, 0, 255, 3, 0, 0, 255, 6, 0, 0, 255];
            Check("rotated-menu-mirror-matches-visible-horizontal-axis",resultImage.PixelWidth==2&&resultImage.PixelHeight==3&&resultPixels.SequenceEqual(expectedPixels));
            nint transformedHandle = transformedPin.WindowHandle;
            pins.CloseAll();await Settle();
            Check("transformed-pin-releases-window-and-budget",!IsWindow(transformedHandle)&&pins.Count==0&&pins.SurfacePixels==0);
            stage="small-and-long-pin-geometry";
            byte[] longPixels = new byte[100 * 3000 * 4]; Array.Fill(longPixels, (byte)255);
            var longImage = BitmapSource.Create(100, 3000, 96, 96, PixelFormats.Bgra32, null, longPixels, 400); longImage.Freeze();
            var longPin = pins.Create(longImage, new PixelPoint(info.X, info.Y));
            pins.ApplyLayout([longPin.Id], new("Small", new[] { new PinLayoutSlot(info.X, info.Y, .02, 1, false, true, false) }));
            longPin.SetZoom(longPin.Zoom / 1.1, new PixelPoint(info.X, info.Y)); await Settle();
            Check("small-zoom-out-never-enlarges",longPin.Zoom < .02 && longPin.PhysicalBounds.Width == 2 && longPin.PhysicalBounds.Height == 55);
            double smallZoom = longPin.Zoom; var smallBounds = longPin.PhysicalBounds;
            foreach(string label in new[]{"水平镜像","顺时针旋转 90°"})
                longPin.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,label)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Settle();
            Check("small-zoom-menu-transforms-preserve-scale",longPin.Zoom == smallZoom && longPin.PhysicalBounds.Width == smallBounds.Height && longPin.PhysicalBounds.Height == smallBounds.Width);
            longPin.OriginalSize(); await Settle();
            Check("long-pin-original-size-is-physical",longPin.PhysicalBounds.Width == 3000 && longPin.PhysicalBounds.Height == 100 && pins.SurfacePixels == 300000);
            longPin.SetZoom(0); await Settle();
            Check("one-pixel-pin-matches-surface-budget",longPin.PhysicalBounds.Width == 1 && longPin.PhysicalBounds.Height == 1 && pins.SurfacePixels == 1);
            pins.CloseAll();

        }
        catch(Exception error)when(error is not OutOfMemoryException){failure=error.GetType().Name+":"+error.HResult.ToString("X8");}
        finally
        {
            pins.CloseAll();
            if(!child.HasExited){if(target!=0){GetWindowThreadProcessId(target,out uint owner);if(owner==child.Id)PostMessage(target,0x0010,0,0);}
                try{await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));}catch(TimeoutException){child.Kill(true);await child.WaitForExitAsync();}}
        }
        File.WriteAllText(Path.Combine(directory,"report.json"),JsonSerializer.Serialize(new{checks,stage,failure,fixtureObtainedForeground,
            limitations="Actual WindowFromPoint/root HWND and foreground observations over owned separate processes. No physical mouse click, global input injection, cursor movement, tray-menu click or external user application coverage."},new JsonSerializerOptions{WriteIndented=true}));
        return failure is null?0:1;
        void Check(string name,bool passed){checks[name]=passed;if(!passed)throw new InvalidOperationException(name);}
        static nint RootAt(NativePoint point)=>GetAncestor(WindowFromPoint(point),2);
        static async Task Settle(){await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);await Task.Delay(100);}
    }
    private sealed record FixtureInfo(long Handle,int ProcessId,int X,int Y);
    [StructLayout(LayoutKind.Sequential)]private readonly record struct NativePoint(int X,int Y);
    [DllImport("user32.dll")]private static extern nint WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")]private static extern nint GetAncestor(nint handle,uint flags);
    [DllImport("user32.dll")]private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool SetForegroundWindow(nint handle);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(nint handle,out uint processId);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool IsWindow(nint handle);
    [DllImport("user32.dll",EntryPoint="PostMessageW")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool PostMessage(nint handle,int message,nint wParam,nint lParam);
}
