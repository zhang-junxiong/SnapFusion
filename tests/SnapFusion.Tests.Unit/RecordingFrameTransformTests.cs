using SnapFusion.Recording.Capture;

namespace SnapFusion.Tests.Unit;

public sealed class RecordingFrameTransformTests
{
    [Fact]
    public void ExactCropExcludesPixelsOutsideTheSelectedRectangle()
    {
        byte[] pixels=Enumerable.Range(0,8*6*4).Select(i=>(byte)i).ToArray();
        byte[] result=FrameTransform.CropResize(pixels,8,6,2,1,4,4,4,4);
        for(int y=0;y<4;y++)for(int x=0;x<4;x++)
        {int p=(y*4+x)*4,s=((y+1)*8+x+2)*4;Assert.Equal(pixels.AsSpan(s,3).ToArray(),result.AsSpan(p,3).ToArray());Assert.Equal(255,result[p+3]);}
        Assert.NotSame(pixels,result);
    }
    [Fact]
    public void BilinearDownscalePreservesAUniformColorAndInput()
    {
        byte[] pixels=new byte[100*80*4];for(int i=0;i<pixels.Length;i+=4){pixels[i]=60;pixels[i+1]=40;pixels[i+2]=220;pixels[i+3]=255;}
        byte[] before=(byte[])pixels.Clone();var result=FrameTransform.CropResize(pixels,100,80,0,0,100,80,20,16);
        Assert.Equal(before,pixels);for(int i=0;i<result.Length;i+=4)Assert.Equal(new byte[]{60,40,220,255},result.AsSpan(i,4).ToArray());
    }
    [Theory]
    [InlineData(-1,0,2,2)]
    [InlineData(0,-1,2,2)]
    [InlineData(3,0,2,2)]
    [InlineData(0,3,2,2)]
    public void InvalidCropCannotReadOutsideTheSource(int left,int top,int width,int height)
        => Assert.Throws<ArgumentException>(()=>FrameTransform.CropResize(new byte[64],4,4,left,top,width,height,2,2));
}
