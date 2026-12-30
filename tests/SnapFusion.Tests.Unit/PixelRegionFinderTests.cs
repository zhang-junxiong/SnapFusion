using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Unit;

public sealed class PixelRegionFinderTests
{
    private static CaptureFrame Frame(int width=1000,int height=550)
    {
        int stride=width*4+8;
        return new(new(-900,-20),width,height,stride,new byte[stride*height]);
    }

    private static void Paint(CaptureFrame frame, PixelRect box, byte value)
    {
        for (int y=box.Y;y<box.Bottom;y++)
        {
            int offset=(y-frame.Origin.Y)*frame.Stride+(box.X-frame.Origin.X)*4;
            Array.Fill(frame.Bgra32,value,offset,box.Width*4);
        }
    }

    [Theory]
    [InlineData(92,36,42)]
    [InlineData(440,44,117)]
    [InlineData(558,330,274)]
    public void FindsBoxesAcrossBothCropSizesOnANegativeOrigin(int width,int height,int dx)
    {
        var f=Frame();
        var box=new PixelRect(-618,51,width,height);
        Paint(f,box,36);
        var hits=PixelRegionFinder.Find(f,f.Bounds,new(box.X+dx,box.Y+19),TestContext.Current.CancellationToken);
        Assert.Equal(box,Assert.Single(hits));
        Assert.Empty(PixelRegionFinder.Find(f,f.Bounds,new(-890,-3),TestContext.Current.CancellationToken));
    }

    [Fact]
    public void RepeatedRowsDoNotMergeOrCrossTheParentWindow()
    {
        var f=Frame();
        for(int i=0;i<4;i++)Paint(f,new(-811,45+50*i,284,38),182);
        PixelRect second = new(-811,95,284,38);
        var point=new PixelPoint(-675,115);
        Assert.Equal(second,Assert.Single(PixelRegionFinder.Find(f,f.Bounds,point,TestContext.Current.CancellationToken)));
        Assert.Empty(PixelRegionFinder.Find(f,new(-755,5,514,385),point,TestContext.Current.CancellationToken));
    }

    [Fact]
    public void FourKScanIsLocalAndCancellable()
    {
        var f=Frame(3840,2160);
        var box=new PixelRect(1322,1690,420,38);
        Paint(f,box,29);
        var before=GC.GetAllocatedBytesForCurrentThread();
        var result=PixelRegionFinder.Find(f,f.Bounds,new(1500,1698),TestContext.Current.CancellationToken);
        long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
        Assert.Equal(box,Assert.Single(result));
        Assert.InRange(bytes,1,2_500_000);
        Assert.Throws<OperationCanceledException>(()=>PixelRegionFinder.Find(f,f.Bounds,new(1500,1698),new(true)));
    }

    [Fact]
    public void ExplicitInkPassSeparatesNeighbouringTextAndDoesNotGuessOnBlanks()
    {
        var f=Frame();
        foreach(var x in new[]{-765,-701})
        for(int i=0;i<5;i++) Paint(f,new(x+i*8,60,4,14),194);
        var p=new PixelPoint(-752,68);
        Assert.Empty(PixelRegionFinder.Find(f,f.Bounds,p,TestContext.Current.CancellationToken));
        var r=Assert.Single(PixelRegionFinder.Find(f,f.Bounds,p,TestContext.Current.CancellationToken,true));
        Assert.True(r.Contains(p));
        Assert.True(r.X < -765 && r.Right <= -710);
        Assert.Empty(PixelRegionFinder.Find(f,f.Bounds,new(-713,68),TestContext.Current.CancellationToken,true));
    }
}
