using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class CaptureReliabilityTests
{
    [Fact]
    public Task TimingRequestsEndAfterOverlappingWindowsOrAnIdleDeadline()=>
        G02TestSupport.RunOnStaDispatcherAsync(async (token,_) =>
        {
            var original=Thread.CurrentThread.Priority;
            var a=new Window();var b=new Window();
            try
            {
                PresentationTiming.Begin(a);PresentationTiming.Begin(b);
                a.Close();
                b.Close();
                Assert.Equal(original,Thread.CurrentThread.Priority);
                var c=new Window();
                try
                {
                    PresentationTiming.Begin(c);
                    await Task.Delay(850,token);
                    Assert.Equal(original,Thread.CurrentThread.Priority);
                }
                finally {c.Close();}
            }
            finally {a.Close();b.Close();}
        },TestContext.Current.CancellationToken,null);

    [Fact]
    public void ShellPanelsRespectGapsAndOnlyIncludeChildOnDemand()
    {
        var system = new ShellPanelSnapshot(8,new(0,0,1920,1080),[]);
        var notification = new PixelRect(1500,200,380,230);
        var calendar = new PixelRect(1500,478,380,590);
        var button = new PixelRect(1560,245,82,25);
        system.SetElements([notification,calendar,button,new(0,0,1920,1080)]);
        Assert.Empty(system.At(new(1550,457),true));
        Assert.Equal(calendar,Assert.Single(system.At(new(1670,543),true)).Bounds);
        Assert.Equal(notification,Assert.Single(system.At(new(1566,252),false)).Bounds);
        Assert.Equal(button,system.At(new(1566,252),true)[1].Bounds);
    }

    [Fact]
    public void HelpAvoidsThePointerAndDoesNotOscillateAtTheBoundary()
    {
        var screen=new Rect(0,0,1600,1000);
        Assert.True(CaptureOverlayWindow.ShouldMoveHelp(screen,new Point(880,34),700,150,false));
        Assert.True(CaptureOverlayWindow.ShouldMoveHelp(screen,new Point(880,191),700,150,true));
        Assert.False(CaptureOverlayWindow.ShouldMoveHelp(screen,new Point(880,191),700,150,false));
        Assert.False(CaptureOverlayWindow.ShouldMoveHelp(screen,new Point(880,300),700,150,true));
        Assert.False(CaptureOverlayWindow.ShouldMoveHelp(new Rect(0,0,500,230),new Point(250,20),400,150,false));
    }

    [Fact]
    public void MetricsAreBoundedAndIgnoreUnfinishedSpans()
    {
        var stats=new CaptureMetrics();
        var key=CaptureStage.EditorHandoff;
        for(int i=1;i<=19;i++) stats.Record(key,2,2+i*Stopwatch.Frequency);
        Assert.Null(stats.Read(key).P95Ms);
        for(int i=20;i<=72;i++) stats.Record(key,2,2+i*Stopwatch.Frequency);
        stats.Record(key,0,100); stats.Record(key,3,2);
        var r=stats.Read(key);
        Assert.Equal(60,r.Count);Assert.Equal(42000d,r.P50Ms);Assert.Equal(69000d,r.P95Ms);
        stats.Clear(); Assert.Equal(0,stats.Read(key).Count);
    }

    [Fact]
    public Task RetryRequiresANewSequenceAndDoesNotOverwriteANewerCopy() =>
        G02TestSupport.RunOnStaDispatcherAsync(async (_,_) =>
        {
            var image=BitmapSource.Create(60,30,96,96,PixelFormats.Bgra32,null,new byte[60*30*4],60*4);
            image.Freeze();
            uint version=1;
            using var receipt=new ClipboardReceipt(image,version,()=>version);
            int writes=0;
            Assert.False(await receipt.RetryAsync((_,_)=>writes++));
            version=2;Assert.True(receipt.Changed);
            Assert.True(await receipt.RetryAsync((_,_)=>writes++));
            int reads=0;
            using var race=new ClipboardReceipt(image,1,()=>++reads>=3 ? 3u : 2u);
            Assert.False(await race.RetryAsync((_,_)=>writes++));
            race.Dispose();Assert.False(await race.RetryAsync((_,_)=>writes++));
            Assert.Equal(1,writes);
        },TestContext.Current.CancellationToken,null);
}
