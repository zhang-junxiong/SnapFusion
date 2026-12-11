using SnapFusion.Qr;

namespace SnapFusion.Tests.Unit;

public sealed class InlineRecognitionQrTests
{
    [Fact]
    public void SameTextPrintedTwiceReturnsTwoIndependentBounds()
    {
        const int w = 1110, h = 575;
        var fixture = Enumerable.Repeat((byte)255, w*h*4).ToArray();
        var qr = QrProvider.Generate("https://example.org/device/AB-041");
        void Place(int x, int y)
        {
            for (int row=0;row<qr.Height;row++)
                Buffer.BlockCopy(qr.Bgra32, row*qr.Width*4, fixture, ((y+row)*w+x)*4, qr.Width*4);
        }
        Place(7,20); Place(573,43);
        var actual = QrProvider.DecodeLocated(fixture,w,h).OrderBy(q=>q.Bounds?.X).ToArray();
        Assert.Equal(2,actual.Length);
        Assert.All(actual,q=>Assert.Equal("https://example.org/device/AB-041",q.Text));
        foreach (var (qrResult,x,y) in new[] { (actual[0],7,20), (actual[1],573,43) })
        {
            Assert.True(qrResult.Bounds.HasValue);
            var box = qrResult.Bounds.Value;
            Assert.InRange(box.X,x,x+140); Assert.InRange(box.Y,y,y+140);
            Assert.InRange(box.X+box.Width,x+360,x+qr.Width);
            Assert.InRange(box.Y+box.Height,y+360,y+qr.Height);
        }
        Assert.Single(QrProvider.Decode(fixture,w,h));
    }
}
