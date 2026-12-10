using SnapFusion.Compare;

namespace SnapFusion.Tests.Unit;

public sealed class ImageDiffTests
{
    private static CancellationToken Token=>TestContext.Current.CancellationToken;
    [Theory]
    [InlineData(ComparisonMode.SideBySide)] [InlineData(ComparisonMode.Overlay)]
    [InlineData(ComparisonMode.Swipe)] [InlineData(ComparisonMode.Difference)]
    public void IdenticalPixelsHaveZeroDifferenceInEveryMode(ComparisonMode mode)
    {
        byte[] source=Solid(3,2,10,20,30);byte[] before=(byte[])source.Clone();
        var result=ImageDiff.Compare(source,3,2,source,3,2,new(mode,PreviewEdge:0),Token);
        Assert.Equal(0,result.Metrics.ChangedPixels);Assert.Equal(6,result.Metrics.ComparedPixels);Assert.Equal(0,result.Metrics.MaximumDelta);
        Assert.Equal(mode==ComparisonMode.SideBySide?6:3,result.Width);Assert.Equal(2,result.Height);Assert.Equal(before,source);
    }
    [Theory]
    [InlineData(99,1)] [InlineData(100,0)] [InlineData(101,0)]
    public void ThresholdIsStrictlyGreaterThanMaximumChannelDelta(int threshold,long expected)
    {
        var result=ImageDiff.Compare(Solid(1,1,0,0,0),1,1,Solid(1,1,100,0,0),1,1,new(ComparisonMode.Difference,Threshold:threshold),Token);
        Assert.Equal(expected,result.Metrics.ChangedPixels);Assert.Equal(100,result.Metrics.MaximumDelta);
        Assert.Equal(expected==1?new byte[]{48,48,230,255}:new byte[]{191,191,191,255},result.Bgra32);
    }
    [Fact]
    public void HiddenTransparentRgbIsIgnoredButAlphaChangesAreCompared()
    {
        byte[] a=[255,0,0,0],b=[0,255,0,0];
        Assert.Equal(0,ImageDiff.Compare(a,1,1,b,1,1,new(),Token).Metrics.ChangedPixels);
        b[3]=1;Assert.Equal(1,ImageDiff.Compare(a,1,1,b,1,1,new(),Token).Metrics.ChangedPixels);
    }
    [Fact]
    public void NegativeManualOffsetsPreserveBothImagesAndExcludeEmptyGaps()
    {
        var options=new ComparisonOptions(ComparisonMode.Difference,ComparisonAlignment.Manual,255,OffsetX:-2,OffsetY:1);
        var layout=ImageRegistration.Resolve(1,1,1,1,options);
        Assert.Equal(new ComparisonLayout(3,2,2,0,0,1,-2,1),layout);
        var result=ImageDiff.Compare(Solid(1,1,1,2,3),1,1,Solid(1,1,1,2,3),1,1,options,Token);
        Assert.Equal(2,result.Metrics.ChangedPixels);Assert.Equal(2,result.Metrics.ComparedPixels);
    }
    [Fact]
    public void OddCenteredSizesUseFloorWithoutStretching()
    {
        var options=new ComparisonOptions(ComparisonMode.Difference,ComparisonAlignment.Centered);
        Assert.Equal(new ComparisonLayout(3,3,1,1,0,0,-1,-1),ImageRegistration.Resolve(2,2,3,3,options));
        var result=ImageDiff.Compare(Solid(2,2,40,50,60),2,2,Solid(3,3,40,50,60),3,3,options,Token);
        Assert.Equal(5,result.Metrics.ChangedPixels);Assert.Equal(9,result.Metrics.ComparedPixels);
    }
    [Theory]
    [InlineData(0)] [InlineData(1)]
    public void SwipeEndpointsSelectOnlyOneWholeImage(double split)
    {
        byte[] a=Solid(2,2,255,0,0),b=Solid(2,2,0,0,255);
        Assert.Equal(split==0?b:a,ImageDiff.Compare(a,2,2,b,2,2,new(ComparisonMode.Swipe,Split:split),Token).Bgra32);
    }
    [Fact]
    public void HalfOpacityActuallyBlendsBothImages()
    {
        var result=ImageDiff.Compare(Solid(1,1,255,0,0),1,1,Solid(1,1,0,0,255),1,1,new(ComparisonMode.Overlay),Token);
        Assert.Equal(new byte[]{128,0,128,255},result.Bgra32);
    }
    [Fact]
    public void ReducedPreviewStillCountsEveryFullResolutionPixel()
    {
        byte[] a=Solid(500,300,10,20,30),b=(byte[])a.Clone();b[^2]=50;
        var result=ImageDiff.Compare(a,500,300,b,500,300,new(ComparisonMode.Difference,PreviewEdge:64),Token);
        Assert.Equal(64,result.Width);Assert.Equal(38,result.Height);Assert.Equal(1,result.Metrics.ChangedPixels);Assert.Equal(150000,result.Metrics.ComparedPixels);
        Assert.Equal(500,result.Metrics.FullWidth);Assert.Equal(300,result.Metrics.FullHeight);
    }
    [Fact]
    public void InvalidOptionsAndCanvasAreRejectedBeforeAllocation()
    {
        Assert.Throws<ArgumentException>(()=>ImageRegistration.Resolve(4096,2048,4096,2048,new(ComparisonMode.Difference,ComparisonAlignment.Manual,OffsetX:1)));
        Assert.Throws<ArgumentException>(()=>ImageRegistration.Resolve(1,1,1,1,new(Opacity:double.NaN)));
        Assert.Throws<ArgumentException>(()=>ImageDiff.Compare(new byte[3],1,1,new byte[4],1,1,new(),Token));
        Assert.Throws<ArgumentException>(()=>ImageRegistration.Resolve(1,1,1,1,new(Threshold:256)));
    }
    [Fact]
    public void CancellationLeavesInputUnchanged()
    {
        byte[] source=Solid(10,10,30,40,50),before=(byte[])source.Clone();using var cancel=new CancellationTokenSource();cancel.Cancel();
        Assert.Throws<OperationCanceledException>(()=>ImageDiff.Compare(source,10,10,source,10,10,new(),cancel.Token));Assert.Equal(before,source);
    }
    [Theory]
    [InlineData(ComparisonMode.SideBySide)] [InlineData(ComparisonMode.Overlay)]
    [InlineData(ComparisonMode.Swipe)] [InlineData(ComparisonMode.Difference)]
    public void OverlappingIgnoreRegionsFollowAWhenCanvasMoves(ComparisonMode mode)
    {
        byte[] a = Solid(4, 1, 20, 20, 20), b = Solid(4, 1, 20, 20, 20);
        b[8] = 255;
        var options = new ComparisonOptions(mode, ComparisonAlignment.Manual, OffsetX: -1,
            IgnoredRegions: [new(-1, 0, 3, 1), new(1, 0, 1, 1), new(100, 0, 2, 1)]);
        var result = ImageDiff.Compare(a, 4, 1, b, 4, 1, options, Token);
        Assert.Equal(2, result.Metrics.ComparedPixels);
        Assert.Equal(1, result.Metrics.ChangedPixels); // Unmasked A-only right edge.
        if (mode == ComparisonMode.Difference)
        {
            Assert.Equal(result.Bgra32[8], result.Bgra32[10]); // Ignored delta is neutral.
            Assert.Equal(new byte[] { 48, 48, 230, 255 }, result.Bgra32[16..]);
        }
    }

    [Fact]
    public void FullIgnoreRegionHasZeroComparedPixelsAndMaximumDelta()
    {
        var options = new ComparisonOptions(ComparisonMode.Difference, IgnoredRegions: [new(0, 0, 2, 1)]);
        var metrics = ImageDiff.Compare(Solid(2, 1, 1, 2, 3), 2, 1, Solid(2, 1, 4, 5, 6), 2, 1, options, Token).Metrics;
        Assert.Equal(0, metrics.ComparedPixels);
        Assert.Equal(0, metrics.MaximumDelta);
        Assert.Equal(0, metrics.ChangedPixels);
        Assert.Throws<ArgumentException>(() => ImageRegistration.Resolve(2, 1, 2, 1, options with { IgnoredRegions = [new(0, 0, 0, 1)] }));
    }
    private static byte[] Solid(int width,int height,byte r,byte g,byte b)
    {var pixels=new byte[width*height*4];for(int i=0;i<pixels.Length;i+=4){pixels[i]=b;pixels[i+1]=g;pixels[i+2]=r;pixels[i+3]=255;}return pixels;}
}
