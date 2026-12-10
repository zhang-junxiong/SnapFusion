using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Theory]
    [InlineData("https://example.org:443/path?q=1", true)]
    [InlineData("http://example.org", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("file:///C:/notes", false)]
    [InlineData("https://expected.example@other.example/path", false)]
    [InlineData("https://example.org\u202e/x", false)]
    [InlineData(@"https://example.org\note", false)]
    [InlineData("WIFI:T:WPA;S:example;;", false)]
    public void InlineRecognitionOpensOnlyUnambiguousWebAddresses(string text, bool expected) =>
        Assert.Equal(expected, QuickEditWindow.TryQrWebUri(text, out _));

    [Fact]
    public Task InlineRecognitionWaitsForRetiringWorkerBeforeSwitchingToQr() => OnSta(async () =>
    {
        var session = new CaptureSession(BuildFrame(), new PixelRect(20,30,100,60));
        var w = new QuickEditWindow(session, NoOutputServices());
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool enteredQr = false;
        w.OcrReader = async (_, token) => { running.SetResult(); await retired.Task; token.ThrowIfCancellationRequested(); return []; };
        w.QrReader = (_,_) => { enteredQr = true; return Task.FromResult<IReadOnlyList<RecognitionItem>>([new("replacement", null)]); };
        try
        {
            _ = w.RunAsync(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            w.EnterRecognition();
            var old = w.StartRecognition(false);
            await running.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var replacement = w.StartRecognition(true);
            Assert.False(enteredQr);
            retired.SetResult();
            await Task.WhenAll(old, replacement);
            Assert.True(enteredQr);
            Assert.Equal("replacement",w.SelectedRecognitionText());
        }
        finally { retired.TrySetResult(); w.CancelSession(); await w.CleanupTask; }
    });

    [Fact]
    public Task InlineRecognitionSelectsLinesOrSubstringsAndDiscardsLateResultsAfterEditing() => OnSta(async () =>
    {
        var session = new CaptureSession(BuildFrame(), new PixelRect(20,30,110,70));
        var w = new QuickEditWindow(session, NoOutputServices());
        var lines = new RecognitionItem[] { new("Code E42", new Int32Rect(4,6,70,9)), new("v1.2",new Int32Rect(4,30,45,9)) };
        w.OcrReader = (_,_) => Task.FromResult<IReadOnlyList<RecognitionItem>>(lines);
        var pending = new TaskCompletionSource<IReadOnlyList<RecognitionItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _ = w.RunAsync(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            w.EnterRecognition(); await w.StartRecognition(false);
            int Hit(double x,double y) => w.RecognitionHit(new Point((session.OutputBounds.X + x-w.WindowBounds.X)/w.Scale,(session.OutputBounds.Y+y-w.WindowBounds.Y)/w.Scale));
            Assert.Equal(0, Hit(12,8)); Assert.Equal(-1,Hit(12,22)); Assert.Equal(1,Hit(12,32));
            w.SelectRecognizedRange(1,0);
            Assert.Equal("Code E42"+Environment.NewLine+"v1.2", w.SelectedRecognitionText());
            var text = Descendants<TextBox>(w).Single(b=>AutomationProperties.GetName(b)=="已选文字，可选择其中一部分");
            text.Select(5,3);
            Assert.Equal("E42",w.SelectedRecognitionText());
            w.SelectRecognizedRange(1,1);
            Assert.Equal("v1.2",w.SelectedRecognitionText());
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            w.OcrReader = (_,_) => { entered.TrySetResult(); return pending.Task; };
            Task obsolete = w.StartRecognition(false);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            session.Document.Add(new AnnotationObject { Kind=AnnotationKind.Mosaic, Bounds=new(0,0,65,35) });
            pending.SetResult(lines);
            await obsolete;
            Assert.Equal("",w.SelectedRecognitionText());
            Assert.DoesNotContain(Descendants<TextBox>(w), b=>AutomationProperties.GetName(b)=="已选文字，可选择其中一部分");
            w.EnterRecognition();
            w.QrReader = (_,_) => Task.FromResult<IReadOnlyList<RecognitionItem>>([new("javascript:alert(1)",null),new("https://example.org/detail",new Int32Rect(5,5,20,20))]);
            await w.StartRecognition(true);
            var open = Descendants<Button>(w).Single(b=> AutomationProperties.GetName(b)=="打开网页");
            Assert.False(open.IsVisible);
            w.SelectRecognizedRange(1,1);
            Assert.Equal("打开 example.org",open.Content);
            Assert.True(open.IsVisible);
            w.ExitRecognition(true);
            Assert.Equal("",w.SelectedRecognitionText());
        }
        finally { pending.TrySetResult([]); w.CancelSession(); await w.CleanupTask; }
    });
}

