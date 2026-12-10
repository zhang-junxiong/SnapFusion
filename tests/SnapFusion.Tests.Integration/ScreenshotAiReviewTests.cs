using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    private static BitmapSource AiTestPixel(byte b,byte g,byte r,byte a=255)
    {
        var img=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{b,g,r,a},4);img.Freeze();return img;
    }

    [Fact]
    public Task ScreenshotAiReviewUsesOnlyVisibleOpaquePixelsAndSendsOnlyAfterConfirmation() => OnSta(async () =>
    {
        var after=await ScreenshotAiPicture.PrepareAsync(AiTestPixel(204,55,180,0),default);
        var before=await ScreenshotAiPicture.PrepareAsync(AiTestPixel(11,22,33),default);
        byte[] visible=new byte[4],encoded=new byte[4];
        after.Preview.CopyPixels(visible,4,0);new FormatConvertedBitmap(ImageTransfer.LoadPng(after.Png),PixelFormats.Bgra32,null,0).CopyPixels(encoded,4,0);
        Assert.Equal(new byte[]{255,255,255,255},visible);Assert.Equal(visible,encoded);
        var sent=new List<ScreenshotAiInput>();var workspace=new ScreenshotAiWorkspace(()=>true,()=>true,(i,_)=>{sent.Add(i);return Task.FromResult("比较结果");});
        var dialog=new ScreenshotAiReviewWindow(workspace,ScreenshotAiTask.Compare,after,before){ShowActivated=false};
        try
        {
            dialog.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Empty(sent);
            var images=Descendants<Image>(dialog).Where(img=>img.Source is not null).ToArray();
            Assert.Contains(images,img=>ReferenceEquals(img.Source,before.Preview));Assert.Contains(images,img=>ReferenceEquals(img.Source,after.Preview));
            var send=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"确认发送到 OpenAI"));
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await dialog.Pending;
            var request=Assert.Single(sent);Assert.Equal(before.Png,request.BeforePng);Assert.Equal(after.Png,request.CurrentPng);Assert.Null(request.Text);
        }
        finally{dialog.Close();}
    });

    [Fact]
    public Task ScreenshotAiReviewTranslationSendsOnlyEditedTextAndSensitiveModeForgetsBaseline() => OnSta(async () =>
    {
        var image=await ScreenshotAiPicture.PrepareAsync(AiTestPixel(2,4,8),default);
        bool allowed=true;var sent=new List<ScreenshotAiInput>();
        var workspace=new ScreenshotAiWorkspace(()=>true,()=>allowed,(input,_)=>{sent.Add(input);return Task.FromResult("驱动");});
        Assert.True(workspace.Remember(image,workspace.Epoch));
        var dialog=new ScreenshotAiReviewWindow(workspace,ScreenshotAiTask.Translate,null,null,"original ABC-123"){ShowActivated=false};
        try
        {
            dialog.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Empty(Descendants<Image>(dialog)); Assert.Empty(sent);
            var text=Descendants<TextBox>(dialog).Single(t=>!t.IsReadOnly);text.Text="selected ABC-123";
            Descendants<Button>(dialog).Single(b=>Equals(b.Content,"确认发送到 OpenAI")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await dialog.Pending;
            var req=Assert.Single(sent);Assert.Null(req.CurrentPng);Assert.Null(req.BeforePng);Assert.Equal("selected ABC-123",req.Text);
            long old=workspace.Epoch; allowed=false;workspace.Revoke();Assert.False(dialog.IsVisible);allowed=true;
            Assert.Null(workspace.Before);Assert.False(workspace.Remember(image,old));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>workspace.SendAsync(req,old,TestContext.Current.CancellationToken));Assert.Single(sent);
        }
        finally{if(dialog.IsVisible)dialog.Close();}
    });
    [Fact]
    public Task ScreenshotAiReviewExitAndCancelledRequestNeverPublishAnAnswerOrResend() => OnSta(async () =>
    {
        int calls=0;
        var waiting=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var workspace=new ScreenshotAiWorkspace(()=>true,()=>true,(_,token)=>{
            calls++;return waiting.Task.WaitAsync(token);});
        var unused=new ScreenshotAiReviewWindow(workspace,ScreenshotAiTask.Translate,null,text:"sample"){ShowActivated=false};
        unused.Show();unused.Close();Assert.Equal(0,calls);
        var dialog=new ScreenshotAiReviewWindow(workspace,ScreenshotAiTask.Translate,null,text:"sample"){ShowActivated=false};
        try
        {
            dialog.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            void Press(string label)=>Descendants<Button>(dialog).Single(b=>Equals(b.Content,label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Press("确认发送到 OpenAI");Assert.Equal(1,calls);Press("取消请求");await dialog.Pending;
            Assert.Empty(Descendants<TextBox>(dialog).Single(t=>t.IsReadOnly).Text);
            waiting.TrySetResult("late");await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Empty(Descendants<TextBox>(dialog).Single(t=>t.IsReadOnly).Text);Assert.Equal(1,calls);
        }
        finally{dialog.Close();}
    });
}