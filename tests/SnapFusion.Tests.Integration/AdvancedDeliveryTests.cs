using System.Windows.Controls;
using System.Windows.Media.Imaging;
using SnapFusion.App;

namespace SnapFusion.Tests.Integration;

public sealed partial class AdvancedToolsWindowTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public Task RejectedOrFailedQrDeliveryRetainsResultAndReportsOnlySuccessfulRetry(bool edit, bool fail) => OnSta(async () =>
    {
        bool accept = false; int attempts = 0; BitmapSource? delivered = null;
        bool Deliver(BitmapSource bitmap)
        {
            attempts++;
            if (!accept)
            {
                if (fail) throw new InvalidOperationException("Owned delivery failure");
                return false;
            }
            delivered = bitmap; return true;
        }
        var window = new AdvancedToolsWindow(null, bitmap => Deliver(bitmap), bitmap => Deliver(bitmap)) { ShowActivated = false };
        string action = edit ? "二维码回到编辑器" : "贴出二维码";
        string success = edit ? "二维码已打开到编辑器。" : "二维码已贴出。";
        try
        {
            window.Show(); await SelectTab(window, 2);
            Named<TextBox>(window, "用于生成二维码的文本").Text = "owned delivery retry fixture";
            await Click(window, "生成二维码");
            var preview = Named<Image>(window, "生成的二维码预览"); var generated = preview.Source;
            Assert.NotNull(generated);
            await Click(window, action);
            Assert.Null(delivered); Assert.Equal(1, attempts); Assert.NotEqual(success, Status(window));
            if (!fail) Assert.Contains("仍保留", Status(window));
            Assert.Same(generated, preview.Source); Assert.True(Button(window, action).IsEnabled); Assert.False(window.IsProcessing);
            accept = true; await Click(window, action);
            Assert.Same(generated, delivered); Assert.Same(generated, preview.Source);
            Assert.Equal(2, attempts); Assert.Equal(success, Status(window));
        }
        finally { window.Close(); }
    });
}
