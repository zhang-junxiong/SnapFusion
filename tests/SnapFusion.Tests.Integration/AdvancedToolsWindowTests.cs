using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;

namespace SnapFusion.Tests.Integration;

public sealed partial class AdvancedToolsWindowTests
{
    [Fact]
    public Task RegionOcrUsesOnlyTheSelectionAndMapsLinesBackToTheFullPreview() => OnSta(async () =>
    {
        var image = Fixture(100, 200);
        var window = new AdvancedToolsWindow(image, _ => false, _ => false) { ShowActivated = false };
        (int Width, int Height) received = default;
        window.OcrReader = (bitmap,_,_) =>
        {
            received = (bitmap.PixelWidth, bitmap.PixelHeight);
            return Task.FromResult<IReadOnlyList<SnapFusion.App.Services.RecognitionItem>>(
                [new("sample", new Int32Rect(4, 5, 8, 9))]);
        };
        try
        {
            window.Show(); await Idle();
            window.SetOcrRegion(new Int32Rect(21, 40, 35, 45));
            await Click(window, "开始文字识别");
            Assert.Equal((35,45), received);
            Assert.True(window.SelectOcrLineAt(new Point(26,46)));
            Assert.False(window.SelectOcrLineAt(new Point(5,6)));
            window.SetOcrRegion(null);
            Assert.False(window.SelectOcrLineAt(new Point(26,46)));
            await Click(window, "开始文字识别");
            Assert.Equal((100,200), received);
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Fact]
    public Task NoImageGivesAnActionableMessageAndLeavesQrGenerationAvailable() => OnSta(async () =>
    {
        var window = new AdvancedToolsWindow(null, _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException()) { ShowActivated = false };
        try
        {
            window.Show(); await Idle();
            await Click(window, "开始文字识别"); Assert.Contains("当前没有图片", Status(window));
            await SelectTab(window, 1);
            await Click(window, "识别二维码"); Assert.Contains("当前没有图片", Status(window));
            await SelectTab(window, 2);
            Assert.True(Button(window, "生成二维码").IsEnabled);
            Assert.False(Button(window, "贴出二维码").IsEnabled);
            Assert.False(window.IsProcessing);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task Utf8LimitRejectsChineseTextBeforeLaunchingProcessing() => OnSta(async () =>
    {
        var window = new AdvancedToolsWindow(null, _ => false, _ => false) { ShowActivated = false };
        try
        {
            window.Show(); await SelectTab(window, 2);
            Named<TextBox>(window, "用于生成二维码的文本").Text = new string('汉', 667);
            await Click(window, "生成二维码");
            Assert.Contains("2000", Status(window));
            Assert.Null(Named<Image>(window, "生成的二维码预览").Source);
            Assert.False(Button(window, "复制二维码图片").IsEnabled);
            Assert.False(window.IsProcessing);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task OversizedDimensionIsRejectedWithoutSilentDownscaling() => OnSta(async () =>
    {
        var image = Fixture(16385, 1);
        var window = new AdvancedToolsWindow(image, _ => false, _ => false) { ShowActivated = false };
        try
        {
            window.Show(); await Idle(); await Click(window, "开始文字识别");
            Assert.Contains("16,384", Status(window));
            Assert.Contains("裁剪", Status(window));
            Assert.Null(Named<Image>(window, "待识别的合成图片").Source);
            Assert.Equal(16385, image.PixelWidth);
            Assert.False(window.IsProcessing);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task RealWorkerQrRoundtripUsesPlainTextAndExplicitImageCallbacks() => OnSta(async () =>
    {
        const string payload = "https://example.invalid/测试?q=SnapFusion&literal=<script>";
        BitmapSource? pinned = null, edited = null;
        var window = new AdvancedToolsWindow(null, bitmap => { pinned = bitmap; return true; }, bitmap => { edited = bitmap; return true; }) { ShowActivated = false };
        AdvancedToolsWindow? decoder = null;
        try
        {
            window.Show(); await SelectTab(window, 2);
            var input = Named<TextBox>(window, "用于生成二维码的文本"); input.Text = payload;
            await Click(window, "生成二维码");
            var image = Assert.IsAssignableFrom<BitmapSource>(Named<Image>(window, "生成的二维码预览").Source);
            Assert.True(image.IsFrozen); Assert.Equal(512, image.PixelWidth); Assert.Equal(512, image.PixelHeight);
            Assert.True(Button(window, "复制二维码图片").IsEnabled);
            await Click(window, "贴出二维码"); await Click(window, "二维码回到编辑器");
            Assert.Same(image, pinned); Assert.Same(image, edited);
            input.Text = "changed";
            Assert.Null(Named<Image>(window, "生成的二维码预览").Source);
            Assert.False(Button(window, "贴出二维码").IsEnabled);
            decoder = new AdvancedToolsWindow(image, _ => false, _ => false) { ShowActivated = false };
            decoder.Show(); await SelectTab(decoder, 1); await Click(decoder, "识别二维码");
            var result = Named<TextBox>(decoder, "二维码识别结果（纯文本）");
            Assert.Equal(payload, result.Text); Assert.True(result.IsReadOnly);
            Assert.True(Button(decoder, "复制二维码文本").IsEnabled);
            Assert.DoesNotContain(Descendants<FrameworkElement>(decoder), item => item is Frame or WebBrowser);
        }
        finally { decoder?.Close(); window.Close(); }
    });

    [Fact]
    public Task CancelAndCloseStopPendingRecognitionWithoutInvokingOutputCallbacks() => OnSta(async () =>
    {
        int outputs = 0;
        var window = new AdvancedToolsWindow(Fixture(128, 64), _ => { outputs++; return true; }, _ => { outputs++; return true; }) { ShowActivated = false };
        try
        {
            window.Show(); await Idle();
            Button(window, "开始文字识别").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert.True(window.IsProcessing);
            Assert.False(Button(window, "开始文字识别").IsEnabled);
            Button(window, "取消处理").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await window.PendingOperation.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            Assert.Contains("已取消", Status(window)); Assert.False(window.IsProcessing);
            Button(window, "开始文字识别").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Task pending = window.PendingOperation;
            window.Close();
            await pending.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            Assert.False(window.IsProcessing); Assert.Equal(0, outputs);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task OcrResultIsEditableAndCopyRemainsAnExplicitCommand() => OnSta(async () =>
    {
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, 800, 140));
            drawing.DrawText(new FormattedText("SnapFusion OCR 2026", System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 42, Brushes.Black, 1), new Point(30, 35));
        }
        var image = new RenderTargetBitmap(800, 140, 96, 96, PixelFormats.Pbgra32); image.Render(visual); image.Freeze();
        var window = new AdvancedToolsWindow(image, _ => false, _ => false) { ShowActivated = false };
        try
        {
            window.Show(); await Idle();
            var text = Named<TextBox>(window, "可编辑的 OCR 识别结果");
            Assert.False(text.IsReadOnly); Assert.False(Button(window, "复制文字结果").IsEnabled);
            await Click(window, "开始文字识别");
            Assert.Equal("SnapFusionOCR2026", text.Text.Replace(" ", "", StringComparison.Ordinal));
            Assert.Contains("识别完成", Status(window));
            Assert.True(Button(window, "复制文字结果").IsEnabled);
            text.Text = "手工核对后的文字";
            Assert.True(Button(window, "复制文字结果").IsEnabled);
            text.Clear(); Assert.False(Button(window, "复制文字结果").IsEnabled);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("en", "Offline English language switch")]
    [InlineData("de", "Größe und fünf Bücher")]
    public Task SelectedLanguageRunsInWorkerAndChangingItClearsOldText(string language, string expected) => OnSta(async () =>
    {
        string previousDirectory = Environment.CurrentDirectory;
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1000, 180));
            drawing.DrawText(new FormattedText(expected, System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 40, Brushes.Black, 1), new Point(30, 40));
        }
        var image = new RenderTargetBitmap(1000, 180, 96, 96, PixelFormats.Pbgra32); image.Render(visual); image.Freeze();
        var window = new AdvancedToolsWindow(image, _ => false, _ => false) { ShowActivated = false };
        try
        {
            window.Show(); await Idle();
            var selector = Named<ComboBox>(window, "OCR语言包");
            selector.SelectedItem = selector.Items.Cast<ComboBoxItem>().Single(x => Equals(x.Tag, language));
            var text = Named<TextBox>(window, "可编辑的 OCR 识别结果");
            await Click(window, "开始文字识别");
            Assert.Equal(expected, text.Text); Assert.True(selector.IsEnabled);
            Assert.Equal(previousDirectory, Environment.CurrentDirectory);
            Assert.DoesNotContain(System.Diagnostics.Process.GetCurrentProcess().Modules.Cast<System.Diagnostics.ProcessModule>(),
                module => module.ModuleName.Equals("tesseract50.dll", StringComparison.OrdinalIgnoreCase));
            selector.SelectedIndex = 0;
            Assert.Empty(text.Text); Assert.False(Button(window, "复制文字结果").IsEnabled);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task OcrTextIsNotRetainedAcrossToolsWindowReopen() => OnSta(async () =>
    {
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, 800, 140));
            drawing.DrawText(new FormattedText("Private OCR text stays local", System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 40, Brushes.Black, 1), new Point(30, 35));
        }
        var image = new RenderTargetBitmap(800, 140, 96, 96, PixelFormats.Pbgra32); image.Render(visual); image.Freeze();
        var first = new AdvancedToolsWindow(image, _ => false, _ => false) { ShowActivated = false };
        AdvancedToolsWindow? second = null;
        try
        {
            first.Show(); await Idle();
            await Click(first, "开始文字识别");
            Assert.Contains("Private", Named<TextBox>(first, "可编辑的 OCR 识别结果").Text);
            first.Close();
            second = new AdvancedToolsWindow(image, _ => false, _ => false) { ShowActivated = false };
            second.Show(); await Idle();
            Assert.Empty(Named<TextBox>(second, "可编辑的 OCR 识别结果").Text);
            Assert.False(Button(second, "复制文字结果").IsEnabled);
        }
        finally { second?.Close(); first.Close(); }
    });

    private static string Status(AdvancedToolsWindow window) => Named<TextBlock>(window, "离线处理状态").Text;
    private static Button Button(Window window, string label) => Descendants<Button>(window).Single(button => Equals(button.Content, label));
    private static T Named<T>(Window window, string name) where T : DependencyObject => Descendants<T>(window).Single(item => AutomationProperties.GetName(item) == name);

    private static async Task Click(AdvancedToolsWindow window, string label)
    {
        var button = Button(window, label); Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        await window.PendingOperation.WaitAsync(TimeSpan.FromSeconds(40), TestContext.Current.CancellationToken);
    }

    private static async Task SelectTab(Window window, int index)
    {
        Descendants<TabControl>(window).Single().SelectedIndex = index; await Idle();
    }

    private static async Task Idle() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static BitmapSource Fixture(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4]; Array.Fill(pixels, (byte)255);
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze(); return bitmap;
    }

    private static async Task OnSta(Func<Task> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint previous = SetThreadDpiAwarenessContext(new nint(-4));
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); completed.TrySetResult(); }
                catch (Exception error) { completed.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run(); SetThreadDpiAwarenessContext(previous);
        }) { IsBackground = true, Name = "SnapFusion isolated offline tools window test" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
    }

    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
}
