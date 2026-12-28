using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App.Diagnostics;

/// <summary>Own full-monitor solid fixture, actual GDI/overlay rendering; metadata only.</summary>
public static class M8PerformanceProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        if(Directory.Exists(directory)&&Directory.EnumerateFileSystemEntries(directory).Any())throw new IOException("PERF_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        var geometry=new DisplayGeometryService();var display=geometry.GetDisplays()[0];var bounds=display.Bounds;
        var fixture=CreateFixture(bounds);
        var capture=new GdiCaptureProvider();var samples=new List<Sample>();string? failure=null;uint beforeGdi=0,afterGdi=0;
        string stage="fixture-show";string? failureCode=null;PixelRect? physicalBounds=null;double dpiX=0,dpiY=0;int sampleIndex=-1;
        using var process=Process.GetCurrentProcess();
        try
        {
            fixture.Show();stage="fixture-geometry";physicalBounds=PlacePhysicalFixture(fixture,bounds);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);await Task.Delay(200);
            var dpi=VisualTreeHelper.GetDpi(fixture);dpiX=dpi.PixelsPerInchX;dpiY=dpi.PixelsPerInchY;
            // This probe deliberately refuses to relabel a scaled/smaller fixture as the native-resolution target.
            if(!GetWindowRect(new WindowInteropHelper(fixture).Handle,out var rect)||
                rect.Left!=bounds.X||rect.Top!=bounds.Y||rect.Right!=bounds.Right||rect.Bottom!=bounds.Bottom)
                throw new InvalidOperationException("PERF_FIXTURE_PHYSICAL_BOUNDS");
            beforeGdi=GetGuiResources(process.Handle,0);
            for(int i=0;i<31;i++)
            {
                sampleIndex=i;stage="capture";
                fixture.Activate();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);Marshal.ThrowExceptionForHR(DwmFlush());
                var elapsed=Stopwatch.StartNew();
                // Preserve this historical slice's measured 80ms preparation cost; the ordinary
                // Workbench now uses a separate desktop-ready barrier and has its own end-to-end probe.
                await Task.Delay(80);
                double preparation = elapsed.Elapsed.TotalMilliseconds;
                var frame=await capture.CaptureAsync(new CaptureRequest(bounds));double captured=elapsed.Elapsed.TotalMilliseconds;
                stage="fixture-pixels";
                foreach(var p in new[]{new PixelPoint(bounds.X+20,bounds.Y+20),new PixelPoint(bounds.Right-20,bounds.Bottom-20),new PixelPoint(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2)})
                    if(frame.GetPixel(p)!=new PixelColor(36,104,172,255))throw new InvalidOperationException("PERF_FIXTURE_OCCLUDED");
                var rendered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var overlay=new CaptureOverlayWindow(frame);
                double constructed = elapsed.Elapsed.TotalMilliseconds;
                overlay.ContentRendered+=(_,_)=>rendered.TrySetResult();
                try
                {
                    stage="overlay-presentation";
                    Task<CaptureFrame?> selection=overlay.SelectAsync();
                    double shown = elapsed.Elapsed.TotalMilliseconds;
                    await rendered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    double renderedAt = elapsed.Elapsed.TotalMilliseconds;
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    double idle = elapsed.Elapsed.TotalMilliseconds;
                    Marshal.ThrowExceptionForHR(DwmFlush());
                    samples.Add(new(i,i==0,captured,elapsed.Elapsed.TotalMilliseconds,preparation,constructed,shown,renderedAt,idle));
                    stage="overlay-release";
                    nint handle=new WindowInteropHelper(overlay).Handle;overlay.Close();
                    if(await selection is not null||IsWindow(handle))throw new InvalidOperationException("PERF_OVERLAY_RELEASE");
                }
                finally{overlay.Close();}
                await Task.Delay(30);
            }
            await Task.Delay(200);afterGdi=GetGuiResources(process.Handle,0);
            stage="complete";
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            failure=error.GetType().Name+":"+error.HResult.ToString("X8");
            failureCode=error.Message is "PERF_FIXTURE_PHYSICAL_BOUNDS" or "PERF_FIXTURE_OCCLUDED" or "PERF_OVERLAY_RELEASE"
                ?error.Message:"PERF_NATIVE_OR_RENDER_FAILURE";
        }
        finally{fixture.Close();}
        var warm=samples.Where(x=>!x.Cold).ToArray();
        double Percentile(Func<Sample,double> value,double p)=>warm.Length==0?0:warm.Select(value).Order().ElementAt((int)Math.Ceiling(warm.Length*p)-1);
        bool withinGate=MeetsMeasuredSliceGate(failure,warm.Length,Percentile(x=>x.OverlayPresentedMs,.95));
        File.WriteAllText(Path.Combine(directory,"report.json"),JsonSerializer.Serialize(new{timestampUtc=DateTimeOffset.UtcNow,failure,failureCode,stage,sampleIndex,physicalBounds,dpiX,dpiY,width=bounds.Width,height=bounds.Height,
            warmSamples=warm.Length,preparationDelayMs=80,captureP50Ms=Percentile(x=>x.CaptureWithPreparationMs,.5),captureP95Ms=Percentile(x=>x.CaptureWithPreparationMs,.95),
            overlayP50Ms=Percentile(x=>x.OverlayPresentedMs,.5),overlayP95Ms=Percentile(x=>x.OverlayPresentedMs,.95),
            measuredSliceWithin200Ms=withinGate,
            beforeGdi,afterGdi,samples,
            limitations=new[]{"Includes 80ms preparation, GDI readback, real overlay construction, ContentRendered and caller DwmFlush.",
                "Excludes global hotkey delivery, Workbench hiding, active recording suspension and actual selection/copy.",
                "Owned solid fixture, metadata-only output; not a complex desktop, clipboard benchmark, mixed-DPI or physical-input acceptance."}},new JsonSerializerOptions{WriteIndented=true}));
        return withinGate?0:1;
    }
    internal static bool MeetsMeasuredSliceGate(string? failure,int warmSamples,double overlayP95Ms) =>
        failure is null&&warmSamples==30&&double.IsFinite(overlayP95Ms)&&overlayP95Ms>=0&&overlayP95Ms<=200;

    internal static Window CreateFixture(PixelRect bounds)
    {
        var fixture=new Window{Title="SnapFusion owned performance fixture",WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=bounds.X,Top=bounds.Y,Width=320,Height=200,
            Topmost=true,ShowInTaskbar=false,Background=new SolidColorBrush(Color.FromRgb(36,104,172))};
        // The synthetic RGB premise is exact, independent of GPU color quantization.
        fixture.SourceInitialized+=(_,_)=>((HwndSource)PresentationSource.FromVisual(fixture)).CompositionTarget.RenderMode=RenderMode.SoftwareOnly;
        return fixture;
    }

    internal static PixelRect PlacePhysicalFixture(Window fixture,PixelRect desired)
    {
        nint handle=new WindowInteropHelper(fixture).Handle;
        if(handle==0)throw new InvalidOperationException("PERF_FIXTURE_PHYSICAL_BOUNDS");
        // A native move can change monitor DPI. Keep WPF's logical extent and the HWND's
        // physical extent in agreement, including the full lower/right half at 200%.
        for(int pass=0;pass<2;pass++)
        {
            DpiScale dpi=VisualTreeHelper.GetDpi(fixture);
            fixture.Width=desired.Width/dpi.DpiScaleX;fixture.Height=desired.Height/dpi.DpiScaleY;
            fixture.UpdateLayout();
            if(!SetWindowPos(handle,new nint(-1),desired.X,desired.Y,desired.Width,desired.Height,0x0010))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        }
        if(!GetWindowRect(handle,out var actual))throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        var observed=PixelRect.FromEdges(actual.Left,actual.Top,actual.Right,actual.Bottom);
        if(observed!=desired)throw new InvalidOperationException("PERF_FIXTURE_PHYSICAL_BOUNDS");
        return observed;
    }
    private sealed record Sample(int Index, bool Cold, double CaptureWithPreparationMs, double OverlayPresentedMs,
        double PreparationMs, double ConstructedMs, double ShownMs, double ContentRenderedMs, double IdleMs);
    [StructLayout(LayoutKind.Sequential)]private struct Rect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetWindowRect(nint handle,out Rect rect);
    [DllImport("user32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool SetWindowPos(nint handle,nint after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool IsWindow(nint handle);
    [DllImport("user32.dll")]private static extern uint GetGuiResources(nint process,uint flag);
    [DllImport("dwmapi.dll")]private static extern int DwmFlush();
}
