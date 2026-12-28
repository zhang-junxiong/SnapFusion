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
    private static Button AiButton(Window dialog, string caption) =>
        Descendants<Button>(dialog).Single(b => Equals(b.Content,caption));

    [Fact]
    public Task ScreenshotAiDraftIncludesOnlyChosenLinesAndOpensLocalAttachment() => OnSta(async () =>
    {
        var image = await ScreenshotAiPicture.PrepareAsync(AiTestPixel(30,50,60),default);
        var submitted = new List<ScreenshotAiInput>();
        var workspace = new ScreenshotAiWorkspace(()=>true,()=>true,(input,_) =>
        { submitted.Add(input); return Task.FromResult("sample draft"); });
        var dialog = new ScreenshotAiReviewWindow(workspace,ScreenshotAiTask.DefectDraft,image) { ShowActivated=false };
        try
        {
            dialog.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            dialog.ShowEvidence([new("chosen",new(0,0,1,1)),new("omit",null)]);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Descendants<CheckBox>(dialog).Single(b=>Equals(b.Content,"chosen")).IsChecked=true;
            AiButton(dialog,"用勾选行替换随图文字").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(submitted);
            AiButton(dialog,"确认发送到 OpenAI").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await dialog.Pending;
            Assert.Equal("chosen",Assert.Single(submitted).Text);
            var result = Descendants<TextBox>(dialog).Single(b=>b.Text=="sample draft");
            Assert.False(result.IsReadOnly);
            result.Text="edited draft";
            BugAttachmentPlan? received = null;
            _ = dialog.Dispatcher.InvokeAsync(() =>
            {
                var child = dialog.OwnedWindows.OfType<BugAttachmentWindow>().SingleOrDefault();
                if (child is null) return;
                received=child.CurrentPlan; child.Close();
            }, DispatcherPriority.ApplicationIdle);
            AiButton(dialog,"整理问题附件…").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.NotNull(received);
            Assert.Same(image.Preview,received.Image); Assert.Null(received.Environment);
            Assert.Equal("edited draft",received.Notes);
            Assert.Single(submitted);
        }
        finally {dialog.Close();}
    });

    [Fact]
    public Task ScreenshotAiOversizedPairRequiresNewPreviewBeforeExplicitSend() => OnSta(async () =>
    {
        byte[] pixels = new byte[1600*1400*4]; new Random(281).NextBytes(pixels);
        for(int i=3;i<pixels.Length;i+=4) pixels[i]=255;
        var image=BitmapSource.Create(1600,1400,96,96,PixelFormats.Bgra32,null,pixels,1600*4); image.Freeze();
        var pic=await ScreenshotAiPicture.PrepareAsync(image,default);
        Assert.True(2 * pic.Png.Length > ScreenshotAiClient.MaxCombinedImageBytes);
        var submitted = new List<ScreenshotAiInput>();
        var workspace = new ScreenshotAiWorkspace(()=>true,()=>true,(input,_) =>
        {submitted.Add(input); return Task.FromResult("done");});
        var dialog = new ScreenshotAiReviewWindow(workspace,ScreenshotAiTask.Compare,pic,pic){ShowActivated=false};
        try
        {
            dialog.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var send=AiButton(dialog,"确认发送到 OpenAI");
            Assert.False(send.IsEnabled);
            AiButton(dialog,"按比例缩小后重新预览").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await dialog.Pending; Assert.Empty(submitted); Assert.True(send.IsEnabled);
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await dialog.Pending;
            var sent=Assert.Single(submitted);
            Assert.True(sent.CurrentPng!.Length+sent.BeforePng!.Length<=ScreenshotAiClient.MaxCombinedImageBytes);
            Assert.True(ImageTransfer.LoadPng(sent.CurrentPng).PixelWidth<1600);
            Assert.Equal(1600,pic.Preview.PixelWidth);
        }
        finally{dialog.Close();}
    });

    [Fact]
    public Task ScreenshotAiRetryKeepsAnswerUntilInputChangesAndBlocksLongText() => OnSta(async () =>
    {
        int calls = 0;
        var workspace = new ScreenshotAiWorkspace(()=>true,()=>true,(_,_)=> ++calls == 1 ?
            Task.FromResult("verified answer") : Task.FromException<string>(new InvalidOperationException("限流")));
        var dialog = new ScreenshotAiReviewWindow(workspace,ScreenshotAiTask.Translate,null,text:"Test"){ ShowActivated=false };
        try
        {
            dialog.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            AiButton(dialog,"确认发送到 OpenAI").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await dialog.Pending;
            AiButton(dialog,"重新发送").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await dialog.Pending;
            Assert.Equal("verified answer",dialog.ResultForCopy());
            Assert.True(AiButton(dialog,"复制结果").IsEnabled);
            var text = Descendants<TextBox>(dialog).Single(b=>!b.IsReadOnly);
            text.Text = new string('x',16001);
            Assert.Empty(dialog.ResultForCopy());
            Assert.False(AiButton(dialog,"确认发送到 OpenAI").IsEnabled);
            text.Text = "SN: 000342";
            var mask = Descendants<Button>(dialog).Single(b=>b.Content is string s && s.StartsWith("隐藏文字中的路径",StringComparison.Ordinal));
            mask.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.DoesNotContain("000342",text.Text); Assert.Equal(2,calls);
        }
        finally {dialog.Close();}
    });

    [Fact]
    public Task ScreenshotAiComparisonRedactionUsesBothOriginsAndDoesNotChangeOriginal() => OnSta(async () =>
    {
        var original = Enumerable.Repeat((byte)255, 6*6*4).ToArray();
        SnapFusion.Compare.ComparisonRegion[] areas = [new(1,1,3,2)];
        var a = ComparisonWindow.MaskedCopy(6,6,original,areas,0,0);
        var b = ComparisonWindow.MaskedCopy(6,6,original,areas,-2,1);
        using var cancel = new CancellationTokenSource();
        var left = await ScreenshotAiPicture.PrepareAsync(a,cancel.Token);
        var right = await ScreenshotAiPicture.PrepareAsync(b,cancel.Token);
        var sent = new List<ScreenshotAiInput>();
        var ws = new ScreenshotAiWorkspace(()=>true,()=>true,(i,_)=>{sent.Add(i);return Task.FromResult("done");});
        var dialog = new ScreenshotAiReviewWindow(ws,ScreenshotAiTask.Compare,right,left){ShowActivated=false};
        try
        {
            dialog.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Empty(sent);
            AiButton(dialog,"确认发送到 OpenAI").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await dialog.Pending;
            var input=Assert.Single(sent);
            foreach (var (bytes, x0, y0) in new[]{(input.BeforePng!,1,1),(input.CurrentPng!,3,0)})
            {
                var pixels=new byte[original.Length];ImageTransfer.LoadPng(bytes).CopyPixels(pixels,24,0);
                for(int y=0;y<6;y++) for(int x=0;x<6;x++)
                {
                    int k=4*(6*y+x);
                    Assert.Equal((byte)(x>=x0&&x<x0+3&&y>=y0&&y<y0+2?0:255),pixels[k]);
                    Assert.Equal(255,pixels[k+3]);
                }
            }
            Assert.All(original,v=>Assert.Equal(255,v));
        }
        finally{dialog.Close();}
    });

    [Fact]
    public Task ScreenshotAiTableSupportsCorrectionsAndSafeTsv() => OnSta(async () =>
    {
        var picture=await ScreenshotAiPicture.PrepareAsync(AiTestPixel(1,2,3),default);
        var ws=new ScreenshotAiWorkspace(()=>true,()=>true,(_,_)=>Task.FromResult("ID\t值\r\n001230\t原文"));
        var dialog=new ScreenshotAiReviewWindow(ws,ScreenshotAiTask.Table,picture){ShowActivated=false};
        try
        {
            dialog.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            AiButton(dialog,"确认发送到 OpenAI").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await dialog.Pending;
            var grid=Descendants<DataGrid>(dialog).Single();
            var rows=Assert.IsType<System.Data.DataView>(grid.ItemsSource);
            rows[1][1]="=1+1";
            Descendants<CheckBox>(dialog).Single(c=>Equals(c.Content,"保留前导零和长编号")).IsChecked=true;
            Assert.Equal("ID\t值\r\n'001230\t'=1+1",dialog.ResultForCopy());
        }
        finally{dialog.Close();}
    });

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
