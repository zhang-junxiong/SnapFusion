using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapFusion.Pin.Windows;

public sealed record PinTextLine(string Text, Int32Rect Bounds);

public sealed partial class PinWindow
{
    private readonly Func<BitmapSource, CancellationToken, Task<IReadOnlyList<PinTextLine>>>? selectText;
    private CancellationTokenSource? textRequest;
    private Grid? textLayer;
    private nint textPreviousForeground;
    internal bool TextSelectionActive => textLayer is not null;

    internal async Task BeginTextSelectionAsync()
    {
        if (selectText is null || TextSelectionActive || closed || !IsVisible || !IsEnabled || IsPassThrough) return;
        if (Content is not Grid presentation) return;

        copyTextRequest?.Cancel();
        var bitmap = GetImage();
        var layer = new Grid { Background = Brushes.Transparent, ClipToBounds = true };
        var message = new TextBlock
        {
            Text = "正在本地识别…（Esc 返回贴图）", Background = Brushes.DarkSlateGray, Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(4, 2, 4, 2), TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false
        };
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        layer.Children.Add(message);
        textLayer = layer;
        presentation.Children.Add(layer);
        CancelWheelZoom();
        dragStart = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        var request = new CancellationTokenSource();
        textRequest = request;
        try
        {
            textPreviousForeground = Native.GetForegroundWindow();
            ApplyStyles(false);
            Focusable = true;
            Activate();
            Focus();
            PreviewKeyDown += OnTextSelectionKey;
            var lines = await selectText(bitmap, request.Token);
            if (request.IsCancellationRequested || !ReferenceEquals(textLayer, layer)) return;

            var canvas = new Canvas { Width = bitmap.PixelWidth, Height = bitmap.PixelHeight, ClipToBounds = true };
            foreach (var line in lines)
            {
                var bounds = line.Bounds;
                if (string.IsNullOrWhiteSpace(line.Text) || bounds.Width < 1 || bounds.Height < 1) continue;
                var field = new TextBox
                {
                    Text = line.Text, IsReadOnly = true, IsUndoEnabled = false, Cursor = Cursors.IBeam,
                    FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"), FontSize = 16,
                    Foreground = Brushes.Black, Background = Brushes.LemonChiffon, BorderThickness = new Thickness(0),
                    Padding = new Thickness(0), TextWrapping = TextWrapping.NoWrap,
                    ToolTip = "拖选字符，Ctrl+C 复制；Esc 返回贴图"
                };
                AutomationProperties.SetName(field, "贴图识别文字");
                var lineBox = new Viewbox { Width = bounds.Width, Height = bounds.Height, Stretch = Stretch.Fill, Child = field };
                Canvas.SetLeft(lineBox, bounds.X);
                Canvas.SetTop(lineBox, bounds.Y);
                canvas.Children.Add(lineBox);
            }
            if (canvas.Children.Count == 0)
            {
                message.Text = "没有识别到文字。Esc 返回贴图。";
                return;
            }
            // The pin is a borderless, stretch-filled physical image. Scaling the canvas and
            // image together keeps every text hit target aligned across zoom and monitor DPI.
            layer.Children.Clear();
            layer.Children.Add(new Viewbox { Stretch = Stretch.Fill, Child = canvas });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (ReferenceEquals(textLayer, layer))
                message.Text = error is InvalidOperationException or TimeoutException ? error.Message : "本地识别失败，Esc 返回贴图后可重试。";
        }
        finally
        {
            if (ReferenceEquals(textRequest, request)) textRequest = null;
            request.Dispose();
        }
    }

    private void OnTextSelectionKey(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape) return;
        EndTextSelection();
        args.Handled = true;
    }

    // Text pins retain their exact original only in memory. An edited pin is always read
    // from its current visible pixels, and recovery files never contain this field.
    private string? originalText;
    private CancellationTokenSource? copyTextRequest;

    internal async Task CopyAllTextAsync(Action<string> write)
    {
        if (selectText is null || closed || !IsVisible || !IsEnabled || IsPassThrough || copyTextRequest is not null ||
            Content is not Grid presentation) return;
        EndTextSelection();
        var source = GetImage();
        using var request = new CancellationTokenSource();
        copyTextRequest = request;
        var message = new TextBlock { Text = "正在本机提取文字…", Background = Brushes.DarkSlateGray,
            Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(5),
            TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false };
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        presentation.Children.Add(message);
        try
        {
            var text = originalText;
            if (text is null)
            {
                var lines = await selectText(source, request.Token);
                if (request.IsCancellationRequested || closed || !IsVisible || !ReferenceEquals(GetImage(), source)) return;
                text = string.Join(Environment.NewLine, lines.Select(l => l.Text).Where(s => !string.IsNullOrWhiteSpace(s)));
            }
            if (text.Length == 0) message.Text = "未识别到文字，剪贴板保持不变。";
            else
            {
                for (int i = 0; ; i++)
                {
                    request.Token.ThrowIfCancellationRequested();
                    try { write(text); break; }
                    catch (System.Runtime.InteropServices.COMException) when (i < 3) { await Task.Delay(60, request.Token); }
                }
                message.Text = "已复制全部文字。";
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        { message.Text = "提取或复制失败，请重试。"; }
        finally
        {
            if (!closed && !request.IsCancellationRequested)
            {
                try { await Task.Delay(1400, request.Token); }
                catch (OperationCanceledException) { }
            }
            presentation.Children.Remove(message);
            if (ReferenceEquals(copyTextRequest, request)) copyTextRequest = null;
        }
    }

    internal void EndTextSelection()
    {
        copyTextRequest?.Cancel();
        if (textLayer is not { } layer) return;
        textRequest?.Cancel();
        textRequest = null;
        textLayer = null;
        PreviewKeyDown -= OnTextSelectionKey;
        if (Content is Grid presentation) presentation.Children.Remove(layer);
        bool ownedFocus = handle != 0 && Native.GetForegroundWindow() == handle;
        Focusable = false;
        ApplyStyles(IsPassThrough);
        if (ownedFocus && textPreviousForeground != handle && Native.IsWindow(textPreviousForeground))
            Native.SetForegroundWindow(textPreviousForeground);
        textPreviousForeground = 0;
    }
}
