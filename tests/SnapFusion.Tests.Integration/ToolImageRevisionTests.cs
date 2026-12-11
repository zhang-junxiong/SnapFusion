using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Fact]
    public Task RedactionExpiresRecognitionAndAttachmentUntilBothRefresh() => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var delayed = new TaskCompletionSource<IReadOnlyList<RecognitionItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await ShowReadyAsync(window);
            var source = Fixture();
            window.SetImage(source);
            foreach (var name in new[] { "OpenAdvancedToolsAsync", "OpenAttachmentAsync" })
                await (Task)typeof(WorkbenchWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;
            var tools = ExitField<AdvancedToolsWindow>(window, "advancedWindow");
            var attachment = ExitField<BugAttachmentWindow>(window, "attachmentWindow");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var text = Descendants<TextBox>(tools).Single(x => AutomationProperties.GetName(x) == "可编辑的 OCR 识别结果");
            var preview = Descendants<Image>(tools).Single(x => AutomationProperties.GetName(x) == "待识别的合成图片");
            var notes = Descendants<TextBox>(attachment).Single();
            notes.Text = "keep reviewed notes";
            tools.OcrReader = (_, _, _) => delayed.Task;
            Button Find(DependencyObject parent, string label) => Descendants<Button>(parent).Single(b => Equals(b.Content, label));
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(Find(tools, "开始文字识别"));
            Task pending = tools.PendingOperation;
            bool calledWriter = false;
            await attachment.SaveToAsync(() =>
            {
                window.Editor!.Document.Add(new AnnotationObject { Kind = AnnotationKind.Mosaic, Bounds = new(0, 0, 32, 32), StrokeWidth = 8 });
                return Path.Combine(directory, "stale.zip");
            }, (_, _, _) => { calledWriter = true; return Task.CompletedTask; });
            delayed.SetResult([new RecognitionItem("superseded private text", new Int32Rect(0, 0, 32, 16))]);
            await pending;
            Assert.False(calledWriter);
            Assert.Empty(text.Text);
            Assert.False(text.CanUndo);
            Assert.Null(preview.Source);
            Assert.False(Find(tools, "复制文字结果").IsEnabled);
            Assert.False(Find(attachment, "导出上述附件…").IsEnabled);
            Assert.Throws<InvalidOperationException>(() => attachment.CurrentPlan);

            var expected = await window.Editor!.ExportAsync();
            static byte[] Pixels(BitmapSource bitmap)
            {
                var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
                byte[] pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
                converted.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
                return pixels;
            }
            Assert.False(Pixels(source).SequenceEqual(Pixels(expected)));
            await attachment.RefreshAsync();
            string output = Path.Combine(directory, "refreshed.zip");
            await attachment.SaveToAsync(() => output);
            Assert.Equal("keep reviewed notes", attachment.CurrentPlan.Notes);
            using var zip = ZipFile.OpenRead(output);
            using var bytes = new MemoryStream();
            using (var entry = zip.GetEntry("screenshot.png")!.Open())
                await entry.CopyToAsync(bytes, TestContext.Current.CancellationToken);
            bytes.Position = 0;
            var png = new PngBitmapDecoder(bytes, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            Assert.Equal(Pixels(expected), Pixels(png));
            Click(Find(tools, "刷新为最新编辑图像"));
            await tools.PendingOperation;
            Assert.Equal(Pixels(expected), Pixels(Assert.IsAssignableFrom<BitmapSource>(preview.Source)));
            Assert.Empty(text.Text);
            BitmapSource? received = null;
            tools.OcrReader = (bitmap, _, _) =>
            {
                received = bitmap;
                return Task.FromResult<IReadOnlyList<RecognitionItem>>([new("visible", new Int32Rect(0, 0, 20, 12))]);
            };
            Click(Find(tools, "开始文字识别"));
            await tools.PendingOperation;
            Assert.Equal(Pixels(expected), Pixels(received!));
            Assert.Equal("visible", text.Text);
            Assert.True(Find(tools, "复制文字结果").IsEnabled);
            window.SetImage(Fixture());
            Assert.Null(preview.Source);
            Assert.Empty(text.Text);
            Assert.False(Find(attachment, "导出上述附件…").IsEnabled);
        }
        finally { delayed.TrySetResult([]); await window.CloseSessionAsync(); }
    });
}
