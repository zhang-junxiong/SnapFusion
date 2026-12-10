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

    internal void EndTextSelection()
    {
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
