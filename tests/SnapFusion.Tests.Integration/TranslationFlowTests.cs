using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Fact]
    public Task LocalTranslationUsesConfirmedTextOnlyAndNeverNeedsCloudCredentials() => OnSta(async () =>
    {
        int cloud = 0;
        bool allowed = true;
        var handler = new LocalModelFixture();
        using var http = new HttpClient(handler);
        var workspace = new ScreenshotAiWorkspace(() => false, () => allowed, (_,_) => { cloud++; return Task.FromResult("unexpected"); })
            { LocalTranslator = new LocalTranslationClient(http) };
        var review = new ScreenshotAiReviewWindow(workspace, ScreenshotAiTask.Translate, null, text:"Driver 0x80070005");
        review.EnableOverlay("Driver 0x80070005",1);
        try
        {
            review.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var name = Descendants<TextBox>(review).Single(t => AutomationProperties.GetName(t)=="本机模型名称");
            var send = AiButton(review,"确认发送到本机");
            Assert.False(send.IsEnabled);
            name.Text = "example/local:7b"; Assert.True(send.IsEnabled);
            Assert.Equal(0,handler.Calls);
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await review.Pending;
            Assert.Equal("驱动 0x80070005",review.ResultForCopy());
            Assert.Equal(1,handler.Calls); Assert.Equal(0,cloud);
            Assert.Equal("http://127.0.0.1:11434/v1/chat/completions", handler.LastUri);
            Assert.True(AiButton(review,"双语对照").IsEnabled);
            AiButton(review,"在图上看").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("驱动 0x80070005",Assert.Single(review.OverlayLines!));
            Assert.False(review.IsVisible);
            var choice = workspace.LastTranslation!.Value with { Service = TranslationService.LmStudio };
            Assert.Equal("驱动",await workspace.TranslateAsync(choice, "Driver",workspace.Epoch,TestContext.Current.CancellationToken));
            Assert.Equal("http://127.0.0.1:1234/v1/chat/completions",handler.LastUri);
            allowed=false; workspace.Revoke();
            Assert.Null(workspace.LastTranslation);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>workspace.TranslateAsync(choice,"Driver",workspace.Epoch,TestContext.Current.CancellationToken));
            Assert.Equal(2,handler.Calls); Assert.Equal(0,cloud);
        }
        finally { review.Close(); }
    });

    [Fact]
    public async Task LocalTranslationRejectsTruncationMissingFieldsCancellationAndNetworkFailure()
    {
        var handler = new LocalModelFixture();
        using var http = new HttpClient(handler);
        var client = new LocalTranslationClient(http);
        var choice = new TranslationChoice(TranslationService.LmStudio, TranslationTarget.Chinese, "model");
        foreach (string mode in new[] {"truncated","missing","failed","oversize","malformed"})
        {
            handler.Mode = mode;
            await Assert.ThrowsAsync<InvalidOperationException>(()=>client.TranslateAsync(choice, "Driver 0x80070005",TestContext.Current.CancellationToken));
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>client.TranslateAsync(choice,"text",new CancellationToken(true)));
        Assert.Equal(5,handler.Calls);
        Assert.Single(ScreenshotAiReviewWindow.Pairs("one\ntwo","一个整体"));
        Assert.Equal(2,ScreenshotAiReviewWindow.Pairs("one\ntwo","一\r\n二").Length);
    }

    [Fact]
    public Task TranslatedOverlayIsViewOnlyAndRevokedOnPrivacyChange() => OnSta(async () =>
    {
        var session = InputSession(120,55);
        var w = new QuickEditWindow(session,NoOutputServices());
        bool allowed = true;
        var workspace = new ScreenshotAiWorkspace(()=>false,()=>allowed,(_,_)=>throw new InvalidOperationException());
        w.OcrReader=(_,_)=>Task.FromResult<IReadOnlyList<RecognitionItem>>([new("Driver",new Int32Rect(4,5,70,18))]);
        try
        {
            _=w.RunAsync(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await w.PreviewReady;
            byte[] before = ImageTransfer.EncodePng(w.Compose());
            w.EnterRecognition(); await w.StartRecognition(false); w.SelectRecognizedRange(0,0);
            w.ShowTranslatedLines(workspace,["驱动"]);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Contains(Descendants<TextBlock>(w), t=>t.Text=="驱动");
            Assert.Equal(before, ImageTransfer.EncodePng(w.Compose()));
            Assert.Equal("Driver",w.SelectedRecognitionText()); Assert.False(session.Document.HasEdits);
            allowed=false; workspace.Revoke();
            Assert.DoesNotContain(Descendants<TextBlock>(w), t=>t.Text=="驱动");
        }
        finally { w.CancelSession();await w.CleanupTask; }
    });

    private sealed class LocalModelFixture : HttpMessageHandler
    {
        public string Mode = "normal";
        public int Calls;
        public string? LastUri;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Calls++;
            LastUri = req.RequestUri!.AbsoluteUri;
            Assert.True(req.RequestUri.IsLoopback); Assert.Null(req.Headers.Authorization);
            using var body = JsonDocument.Parse(await req.Content!.ReadAsByteArrayAsync(ct));
            string json = body.RootElement.GetRawText();
            Assert.DoesNotContain("image", json);
            Assert.DoesNotContain("0x80070005", json);
            var text = body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
            if (Mode == "failed") throw new HttpRequestException("private response");
            string result = Mode == "missing" ? "驱动" : text.Replace("Driver","驱动");
            var envelope = JsonSerializer.Serialize(new { choices = new[] { new
                { finish_reason = Mode == "truncated" ? "length" : "stop", message = new { content = result } } } });
            var response = Mode switch { "malformed" => "?", "oversize" => new string('x',1024*1024+1), _ => envelope };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response,Encoding.UTF8,"application/json") };
        }
    }
}
