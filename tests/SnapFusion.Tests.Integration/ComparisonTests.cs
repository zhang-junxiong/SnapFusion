using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Compare;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class ComparisonTests
{
    [Fact]
    public async Task RealWorkerReturnsKnownDifferencePixelsAndFullResolutionMetrics()
    {
        CancellationToken token=TestContext.Current.CancellationToken;
        byte[] a=Pixels(4,3),b=(byte[])a.Clone();b[4]=50;b[8+1]=60;byte[] both=[..a,..b];
        using var worker=new WorkerClient();
        var packet=await worker.RunAsync(new(WorkerOperation.Compare,4,3,SecondWidth:4,SecondHeight:3,Comparison:new(ComparisonMode.Difference,PreviewEdge:0)),both,token);
        Assert.True(packet.Message.Success);Assert.Equal(2,packet.Message.Comparison!.ChangedPixels);Assert.Equal(12,packet.Message.Comparison.ComparedPixels);
        Assert.Equal(new byte[]{48,48,230,255},packet.Pixels.AsSpan(4,4).ToArray());Assert.Equal(new byte[]{48,48,230,255},packet.Pixels.AsSpan(8,4).ToArray());
        Assert.Equal(48,packet.Pixels.Length);Assert.Equal(4,packet.Message.Width);Assert.Equal(3,packet.Message.Height);
    }
    [Fact]
    public Task RealControlsSwitchAlignThresholdAndExportPngWithoutChangingSources()=>OnSta(async()=>
    {
        using var directory=new TestDirectory();var window=new ComparisonWindow();window.Show();
        byte[] first=Pixels(4,4),second=(byte[])first.Clone();second[(1*4+1)*4]=255;
        string original=Path.Combine(directory.Path,"source.png");var bitmap=Bitmap(first,4,4);ImageTransfer.Save(bitmap,original);byte[] sourceFile=File.ReadAllBytes(original);
        try
        {
            await window.SetImageAsync(true,bitmap,original);await window.SetImageAsync(false,Bitmap(second,4,4));await window.PendingOperation;
            Assert.Equal(1,window.CurrentMetrics!.ChangedPixels);
            Named<ComboBox>(window,"查看").SelectedIndex=1;await window.PendingOperation;Assert.Equal(1,window.CurrentMetrics.ChangedPixels);
            Named<ComboBox>(window,"对齐").SelectedIndex=2;
            Named<TextBox>(window,"B 的 X").Text="1";Named<TextBox>(window,"Y").Text="0";await Click(window,"应用偏移");await window.PendingOperation;
            Assert.Equal(9,window.CurrentMetrics.ChangedPixels);Assert.Equal(20,window.CurrentMetrics.ComparedPixels);
            Named<Slider>(window,"差异阈值").Value=255;await window.PendingOperation;Assert.Equal(8,window.CurrentMetrics.ChangedPixels);
            string output=Path.Combine(directory.Path,"diff.png");await window.ExportDifferenceAsync(output, TestContext.Current.CancellationToken);
            var result=ImageTransfer.LoadFile(output);Assert.Equal(5,result.PixelWidth);Assert.Equal(4,result.PixelHeight);
            byte[] pixels=new byte[5*4*4];result.CopyPixels(pixels,20,0);Assert.Equal(new byte[]{48,48,230,255},pixels.AsSpan(0,4).ToArray());
            await Assert.ThrowsAsync<InvalidOperationException>(()=>window.ExportDifferenceAsync(original, TestContext.Current.CancellationToken));Assert.Equal(sourceFile,File.ReadAllBytes(original));
            Named<TextBox>(window,"B 的 X").Text="not-a-number";await Click(window,"应用偏移");
            Assert.False(Descendants(window).OfType<Button>().Single(x=>Equals(x.Content,"保存差异 PNG…")).IsEnabled);
        }
        finally{window.Close();await window.CleanupTask;}
    });
    [Fact]
    public Task RapidParameterChangesOnlyPublishTheLatestResultAndCloseReleasesWorker()=>OnSta(async()=>
    {
        var window=new ComparisonWindow();window.Show();
        try
        {
            byte[] a=Pixels(600,400),b=(byte[])a.Clone();b[0]=255;
            await window.SetImageAsync(true,Bitmap(a,600,400));await window.SetImageAsync(false,Bitmap(b,600,400));
            var slider=Named<Slider>(window,"差异阈值");for(int i=0;i<20;i++)slider.Value=i%2==0?255:0;
            await window.PendingOperation;Assert.Equal(1,window.CurrentMetrics!.ChangedPixels);
            Named<ComboBox>(window,"查看").SelectedIndex=2;Named<Slider>(window,"A 占比").Value=100;await window.PendingOperation;
            var displayed=(BitmapSource)Named<Image>(window,"实际图片对比预览").Source;byte[] output=new byte[a.Length];displayed.CopyPixels(output,600*4,0);Assert.Equal(a,output);
            Named<ComboBox>(window,"查看").SelectedIndex=3;window.SuspendForCoreCapture();await window.PendingOperation;Assert.False(window.IsVisible);
        }
        finally{window.Close();await window.CleanupTask;}
        Assert.True(await WorkerClient.Gate.WaitAsync(0));WorkerClient.Gate.Release();
    });
    [Fact]
    public async Task KilledComparisonWorkerReleasesGateAndNextComparisonWorks()
    {
        CancellationToken token=TestContext.Current.CancellationToken;
        using var worker=new WorkerClient();byte[] pixels=new byte[1600*1000*8];
        Task<WorkerPacket<WorkerResponse>> pending=worker.RunAsync(new(WorkerOperation.Compare,1600,1000,SecondWidth:1600,SecondHeight:1000,Comparison:new(ComparisonMode.Difference)),pixels,token);
        var timer=Stopwatch.StartNew();while(worker.ActiveProcessId is null&&timer.Elapsed<TimeSpan.FromSeconds(5))await Task.Delay(10,token);
        Assert.NotNull(worker.ActiveProcessId);using(var process=Process.GetProcessById(worker.ActiveProcessId!.Value)){process.Kill();await process.WaitForExitAsync(token);}
        Exception? failure=await Record.ExceptionAsync(async()=>await pending);Assert.NotNull(failure);
        var next=await worker.RunAsync(new(WorkerOperation.Compare,1,1,SecondWidth:1,SecondHeight:1,Comparison:new()),new byte[8],token);Assert.True(next.Message.Success);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task DifferenceExportCannotReplaceEitherSourceThroughDirectoryAlias(bool first)=>OnSta(async()=>
    {
        using var directory=new TestDirectory();
        string originals=Path.Combine(directory.Path,"originals"),alias=Path.Combine(directory.Path,"alias");Directory.CreateDirectory(originals);
        var window=new ComparisonWindow();
        window.SourceInitialized+=(_,_)=>((System.Windows.Interop.HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
        try
        {
            await CreateJunctionAsync(directory.Path,alias,originals);
            Assert.True((File.GetAttributes(alias)&FileAttributes.ReparsePoint)!=0);
            window.Show();byte[] a=Pixels(4,4),b=(byte[])a.Clone();b[0]=255;
            string sourceA=Path.Combine(originals,"a.png"),sourceB=Path.Combine(originals,"b.png");
            ImageTransfer.Save(Bitmap(a,4,4),sourceA);ImageTransfer.Save(Bitmap(b,4,4),sourceB);
            byte[] beforeA=File.ReadAllBytes(sourceA),beforeB=File.ReadAllBytes(sourceB);
            await window.SetImageAsync(true,ImageTransfer.LoadFile(sourceA),sourceA);
            await window.SetImageAsync(false,ImageTransfer.LoadFile(sourceB),sourceB);await window.PendingOperation;
            string destination=Path.Combine(alias,first?"a.png":"b.png");
            Exception? failure=await Record.ExceptionAsync(()=>window.ExportDifferenceAsync(destination, TestContext.Current.CancellationToken));
            Assert.Equal(beforeA,File.ReadAllBytes(sourceA));Assert.Equal(beforeB,File.ReadAllBytes(sourceB));
            Assert.True(failure is IOException or UnauthorizedAccessException);Assert.Empty(Directory.GetFiles(originals,"*.tmp"));
            string safe=Path.Combine(alias,"difference.png");await window.ExportDifferenceAsync(safe, TestContext.Current.CancellationToken);
            Assert.Equal(4,ImageTransfer.LoadFile(safe).PixelWidth);
            Assert.Equal(beforeA,File.ReadAllBytes(sourceA));Assert.Equal(beforeB,File.ReadAllBytes(sourceB));
            // Both successful and failed exports must release the source handles.
            using var writableA=File.Open(sourceA,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
            using var writableB=File.Open(sourceB,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        }
        finally
        {
            window.Close();await window.CleanupTask;
            if(Directory.Exists(alias)&&(File.GetAttributes(alias)&FileAttributes.ReparsePoint)!=0)Directory.Delete(alias,false);
        }
    });
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task MissingSourceStillExportsLoadedPixels(bool missingDirectory)=>OnSta(async()=>
    {
        using var directory=new TestDirectory();string folder=Path.Combine(directory.Path,"source");Directory.CreateDirectory(folder);
        string source=Path.Combine(folder,"a.png"),output=Path.Combine(directory.Path,"difference.png");var bitmap=Bitmap(Pixels(4,4),4,4);ImageTransfer.Save(bitmap,source);
        var window=new ComparisonWindow();
        try
        {
            await window.SetImageAsync(true,ImageTransfer.LoadFile(source),source);await window.SetImageAsync(false,bitmap);await window.PendingOperation;
            File.Delete(source);if(missingDirectory)Directory.Delete(folder,false);
            await window.ExportDifferenceAsync(output, TestContext.Current.CancellationToken);Assert.Equal(4,ImageTransfer.LoadFile(output).PixelWidth);Assert.False(File.Exists(source));
        }
        finally{window.Close();await window.CleanupTask;}
    });
    [Fact]
    public Task SharedInputFileCanExportAndReleaseBothReadGuards()=>OnSta(async()=>
    {
        using var directory=new TestDirectory();string source=Path.Combine(directory.Path,"same.png");var bitmap=Bitmap(Pixels(4,4),4,4);ImageTransfer.Save(bitmap,source);byte[] before=File.ReadAllBytes(source);
        var window=new ComparisonWindow();
        try
        {
            await window.SetImageAsync(true,bitmap,source);await window.SetImageAsync(false,bitmap,source);await window.PendingOperation;
            await window.ExportDifferenceAsync(Path.Combine(directory.Path,"difference.png"), TestContext.Current.CancellationToken);Assert.Equal(before,File.ReadAllBytes(source));
            using var writable=File.Open(source,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        }
        finally{window.Close();await window.CleanupTask;}
    });
    [Fact]
    public Task BusySecondSourceFailsWithoutOutputAndReleasesFirstGuard()=>OnSta(async()=>
    {
        using var directory=new TestDirectory();string a=Path.Combine(directory.Path,"a.png"),b=Path.Combine(directory.Path,"b.png"),output=Path.Combine(directory.Path,"difference.png");var bitmap=Bitmap(Pixels(4,4),4,4);ImageTransfer.Save(bitmap,a);ImageTransfer.Save(bitmap,b);
        var window=new ComparisonWindow();
        try
        {
            await window.SetImageAsync(true,bitmap,a);await window.SetImageAsync(false,bitmap,b);await window.PendingOperation;
            using(var writer=File.Open(b,FileMode.Open,FileAccess.ReadWrite,FileShare.Read))
            {
                await Assert.ThrowsAsync<IOException>(()=>window.ExportDifferenceAsync(output, TestContext.Current.CancellationToken));Assert.False(File.Exists(output));
                using var firstWritable=File.Open(a,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
            }
            await window.ExportDifferenceAsync(output, TestContext.Current.CancellationToken);Assert.Equal(4,ImageTransfer.LoadFile(output).PixelWidth);
        }
        finally{window.Close();await window.CleanupTask;}
    });
    [Fact]
    public async Task ComparisonProbeCanRunTwiceInSameDirectory()
    {
        using var directory=new TestDirectory();var root=new DirectoryInfo(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"SnapFusion.slnx")))root=root.Parent;
        Assert.NotNull(root);
#if DEBUG
        const string configuration="Debug";
#else
        const string configuration="Release";
#endif
        string executable=Path.Combine(root.FullName,"src","SnapFusion.App","bin",configuration,"net10.0-windows","SnapFusion.exe");
        for(int run=0;run<2;run++)
        {
            var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
            info.ArgumentList.Add("--m7-poc");info.ArgumentList.Add(directory.Path);info.Environment["DOTNET_ROOT"]=Path.Combine(root.FullName,".tools","dotnet");
            using var process=Process.Start(info)!;using var cancel=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);cancel.CancelAfter(TimeSpan.FromSeconds(45));
            try{await process.WaitForExitAsync(cancel.Token);}catch(OperationCanceledException){process.Kill(true);throw;}
            string json=await File.ReadAllTextAsync(Path.Combine(directory.Path,"report.json"),TestContext.Current.CancellationToken);
            Assert.True(process.ExitCode==0,json);using var report=System.Text.Json.JsonDocument.Parse(json);
            var checks=report.RootElement.GetProperty("checks").EnumerateObject().ToArray();Assert.Equal(28,checks.Length);Assert.All(checks,c=>Assert.True(c.Value.GetBoolean(),c.Name));
        }
    }
    private static async Task CreateJunctionAsync(string root,string link,string target)
    {
        string allowed=Path.GetFullPath(root)+Path.DirectorySeparatorChar;
        Assert.StartsWith(allowed,Path.GetFullPath(link),StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(allowed,Path.GetFullPath(target),StringComparison.OrdinalIgnoreCase);
        var info=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell","v1.0","powershell.exe"))
        {UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true};
        info.ArgumentList.Add("-NoLogo");info.ArgumentList.Add("-NoProfile");info.ArgumentList.Add("-NonInteractive");info.ArgumentList.Add("-Command");
        info.ArgumentList.Add("$ErrorActionPreference='Stop'; New-Item -ItemType Junction -Path $env:SNAPFUSION_TEST_LINK -Target $env:SNAPFUSION_TEST_TARGET | Out-Null");
        info.Environment["SNAPFUSION_TEST_LINK"]=Path.GetFullPath(link);info.Environment["SNAPFUSION_TEST_TARGET"]=Path.GetFullPath(target);
        using var process=Process.Start(info)!;await process.WaitForExitAsync(TestContext.Current.CancellationToken);Assert.Equal(0,process.ExitCode);
    }
    private static byte[] Pixels(int width,int height){var pixels=new byte[width*height*4];for(int i=0;i<pixels.Length;i+=4){pixels[i]=10;pixels[i+1]=20;pixels[i+2]=30;pixels[i+3]=255;}return pixels;}
    private static BitmapSource Bitmap(byte[] pixels,int width,int height){var result=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);result.Freeze();return result;}
    private static async Task Click(ComparisonWindow window,string text){var button=Descendants(window).OfType<Button>().Single(x=>Equals(x.Content,text));Assert.True(button.IsEnabled);button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await window.PendingCommand;}
    private static T Named<T>(DependencyObject root,string name)where T:DependencyObject=>Descendants(root).OfType<T>().Single(x=>AutomationProperties.GetName(x)==name);
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root){for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var next=VisualTreeHelper.GetChild(root,i);yield return next;foreach(var child in Descendants(next))yield return child;}}
    private static async Task OnSta(Func<Task> action)
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{var dispatcher=Dispatcher.CurrentDispatcher;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async()=>{try{await action();done.TrySetResult();}catch(Exception ex){done.TrySetException(ex);}finally{dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);}}));Dispatcher.Run();}){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();await done.Task.WaitAsync(TimeSpan.FromSeconds(45),TestContext.Current.CancellationToken);
    }
    private sealed class TestDirectory:IDisposable
    {public string Path{get;}=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"SnapFusion-compare-"+Guid.NewGuid().ToString("N"));public TestDirectory(){Directory.CreateDirectory(Path);}public void Dispose(){Directory.Delete(Path,true);}}
}
