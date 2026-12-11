using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App;

public sealed partial class QuickEditWindow
{
    private enum ReadMode { Choose, Ocr, Qr }
    private StackPanel recognitionToolPanel = null!;
    private Panel recognitionMainTools = null!;
    private StackPanel? readPanel;
    private WrapPanel? readActions;
    private Canvas? readOverlay;
    private TextBox? readText;
    private TextBlock? readStatus;
    private ComboBox? qrChoices;
    private Button? copySelectedButton, copyAllButton, openLinkButton;
    private IReadOnlyList<RecognitionItem> readItems = [];
    private int readFirst = -1, readLast = -1;
    private bool recognitionOpen, readDragging, syncingQr;
    private ReadMode readMode;
    private CancellationTokenSource? readCancellation;
    private Task recognitionCleanup = Task.CompletedTask;

    internal Func<BitmapSource, CancellationToken, Task<IReadOnlyList<RecognitionItem>>> OcrReader { get; set; } = LocalRecognitionService.RecognizeTextAsync;
    internal Func<BitmapSource, CancellationToken, Task<IReadOnlyList<RecognitionItem>>> QrReader { get; set; } = LocalRecognitionService.RecognizeQrAsync;

    internal void EnterRecognition()
    {
        if (finished || IsOutputPending || recognitionOpen) return;
        if (textEditor is { } active) CommitText(active);
        CommitPropertyInputs();
        SelectTool(InlineTool.Select);
        SelectObject(null);
        SetHover(null);
        recognitionOpen = true;
        var root = (Canvas)Content;
        readOverlay = new Canvas { ClipToBounds = true, IsHitTestVisible = false };
        root.Children.Insert(root.Children.IndexOf(toolbar), readOverlay);
        readPanel = new StackPanel();
        recognitionToolPanel.Children.Insert(0, readPanel);
        recognitionMainTools.Visibility = Visibility.Collapsed;
        propertyBand.Visibility = Visibility.Collapsed;
        readActions = new WrapPanel();
        readPanel.Children.Add(readActions);
        Button ActionButton(string label, Action run)
        {
            var button = new Button { Content = label, Margin = new Thickness(2), Padding = new Thickness(7,2,7,2), MinHeight = 28 };
            AutomationProperties.SetName(button, label);
            button.Click += (_, _) => run();
            readActions.Children.Add(button);
            return button;
        }
        ActionButton("提取文字", () => _ = StartRecognition(false));
        ActionButton("本地表格", () => _ = StartRecognition(false, table: true));
        ActionButton("扫码", () => _ = StartRecognition(true));
        copySelectedButton = ActionButton("复制所选", () => _ = CopyRecognitionAsync(false));
        copyAllButton = ActionButton("复制全部", () => _ = CopyRecognitionAsync(true));
        openLinkButton = ActionButton("打开网页", OpenRecognizedUri);
        if (HasAiRecognitionActions())
        {
            Button? ai = null;
            ai = ActionButton("AI 处理…", () =>
            {
                var menu = new ContextMenu { PlacementTarget = ai, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                AddAiRecognitionActions(menu.Items, SelectedRecognitionText);
                if (menu.Items.Count > 0) menu.IsOpen = true;
            });
        }
        ActionButton("返回移动", () => ExitRecognition(true));
        readStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(4,2,4,2) };
        UiTheme.SetThemeBrush(readStatus, TextBlock.ForegroundProperty, "ForegroundBrush", Colors.Black);
        AutomationProperties.SetName(readStatus, "识别状态");
        readPanel.Children.Add(readStatus);
        qrChoices = new ComboBox { Margin = new Thickness(3,2,3,2), Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(qrChoices, "选择二维码");
        qrChoices.SelectionChanged += (_, _) =>
        {
            if (!syncingQr && readMode == ReadMode.Qr && qrChoices.SelectedIndex >= 0)
                SelectRecognizedRange(qrChoices.SelectedIndex, qrChoices.SelectedIndex);
        };
        readPanel.Children.Add(qrChoices);
        readText = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MaxHeight = 72, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(3,2,3,2) };
        AutomationProperties.SetName(readText, "已选文字，可选择其中一部分");
        readPanel.Children.Add(readText);
        SetReadingStatus("点击提取文字或扫码，仅在本机识别当前选区。Esc 返回移动。");
        SyncReadingActions();
        RefreshLayout();
        Keyboard.Focus(this);
    }

    internal void ExitRecognition(bool redraw)
    {
        if (!recognitionOpen) return;
        recognitionOpen = false;
        toolbarAnchorSelection = null; // Re-anchor the shorter editing strip unless manually positioned.
        readCancellation?.Cancel(); readCancellation = null;
        EndRecognitionDrag();
        if (readText is not null) readText.Clear();
        if (qrChoices is not null) qrChoices.Items.Clear();
        if (readOverlay is not null) ((Canvas)Content).Children.Remove(readOverlay);
        if (readPanel is not null) recognitionToolPanel.Children.Remove(readPanel);
        readItems = []; readFirst = readLast = -1; readMode = ReadMode.Choose;
        readOverlay = null; readPanel = null; readActions = null; readStatus = null;
        readText = null; qrChoices = null; copySelectedButton = copyAllButton = openLinkButton = null;
        recognitionMainTools.Visibility = Visibility.Visible;
        if (redraw && !finished) { SelectTool(InlineTool.Select); RefreshLayout(); Keyboard.Focus(this); }
    }

    internal Task StartRecognition(bool qr) => StartRecognition(qr, table: false);

    private Task StartRecognition(bool qr, bool table)
    {
        if (!recognitionOpen || finished || IsOutputPending) return Task.CompletedTask;
        readCancellation?.Cancel();
        EndRecognitionDrag();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        readCancellation = cancellation;
        readMode = qr ? ReadMode.Qr : ReadMode.Ocr;
        readItems = []; readFirst = readLast = -1; readOverlay!.Children.Clear();
        readText!.Clear(); qrChoices!.Items.Clear();
        SetReadingStatus(qr ? "正在本机识别二维码…" : "正在本机提取文字…");
        SyncReadingActions(); RefreshLayout();
        // The local OCR/QR child is exclusive. Cancellation first tears down the previous
        // worker; launching a replacement before that cleanup races its admission gate.
        recognitionCleanup = RunRecognitionAsync(qr, table, cancellation, recognitionCleanup);
        return recognitionCleanup;
    }

    private async Task RunRecognitionAsync(bool qr, bool table, CancellationTokenSource cts, Task prior)
    {
        var token = cts.Token;
        var current = session;
        int revision = current.Revision;
        bool StillCurrent() => !token.IsCancellationRequested && recognitionOpen && !finished &&
            ReferenceEquals(readCancellation, cts) && ReferenceEquals(current, session) && revision == current.Revision;
        try
        {
            await prior;
            token.ThrowIfCancellationRequested();
            if (!StillCurrent()) return;
            // Use exactly the copy/save/export composition, including crop and privacy effects.
            var image = await rendering.ExportAsync(current.Document, token);
            token.ThrowIfCancellationRequested();
            if (!StillCurrent()) return;
            var result = await (qr ? QrReader : OcrReader)(image, token);
            if (!StillCurrent()) return;
            readItems = result.Where(r => !string.IsNullOrWhiteSpace(r.Text)).ToArray();
            if (readItems.Count == 0)
                SetReadingStatus(qr ? "当前选区未发现二维码。" : "当前选区未识别到文字。");
            else if (table)
            {
                var blocks = readItems;
                var layout = await LocalTableLayout.ReadAsync(image, blocks, OcrReader, token);
                if (!StillCurrent()) return;
                var dialog = new LocalTableWindow(image, layout) { Owner = this };
                bool previousSuppression = suppressDeactivate;
                suppressDeactivate = true;
                try { dialog.ShowDialog(); }
                finally { suppressDeactivate = previousSuppression; }
                if (!StillCurrent()) return;
                SetReadingStatus("已返回截图，可以继续编辑或复制。");
            }
            else if (qr)
            {
                syncingQr = true;
                try
                {
                    for (int i = 0; i < readItems.Count; i++)
                        qrChoices!.Items.Add($"二维码 {i+1} · {ShortQrLabel(readItems[i].Text)}");
                }
                finally { syncingQr = false; }
                SelectRecognizedRange(0, 0);
                SetReadingStatus($"找到 {readItems.Count} 个二维码。点图中标记或从列表选择；仅在点击后打开网页。");
            }
            else SetReadingStatus($"识别到 {readItems.Count} 行：点一行或拖过多行；可在下方只选择错误码等片段。");
            SyncReadingActions(); DrawReadBoxes(); RefreshLayout();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            if (StillCurrent()) { SetReadingStatus(err is InvalidOperationException or TimeoutException ? err.Message : "识别失败，请重试。"); RefreshLayout(); }
        }
        finally
        {
            if (ReferenceEquals(readCancellation, cts)) readCancellation = null;
            cts.Dispose();
        }
    }

    private void SetReadingStatus(string message)
    {
        if (readStatus is not null) readStatus.Text = message;
    }

    private void LayoutRecognitionOverlay()
    {
        if (readOverlay is null) return;
        var output = session.OutputBounds;
        Canvas.SetLeft(readOverlay, (output.X - windowBounds.X) / scale);
        Canvas.SetTop(readOverlay, (output.Y - windowBounds.Y) / scale);
        readOverlay.Width = output.Width / scale;
        readOverlay.Height = output.Height / scale;
        DrawReadBoxes();
    }

    private static readonly Brush ReadTint = FrozenColor(0x24,0x38,0xA1,0xEF);
    private static readonly Brush ReadSelected = FrozenColor(0x75,0x15,0xA7,0xE8);
    private static Brush FrozenColor(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a,r,g,b)); brush.Freeze(); return brush;
    }

    private void DrawReadBoxes()
    {
        if (readOverlay is null) return;
        readOverlay.Children.Clear();
        for (int i = 0; i < readItems.Count; i++)
        {
            if (readItems[i].Bounds is not { Width: > 0, Height: > 0 } b) continue;
            bool selected = i >= Math.Min(readFirst,readLast) && i <= Math.Max(readFirst,readLast);
            var box = new Rectangle { Width = b.Width/scale, Height = b.Height/scale,
                Fill = selected ? ReadSelected : ReadTint, Stroke = selected ? Brushes.DeepSkyBlue : Brushes.DodgerBlue, StrokeThickness = selected ? 1.5 : 1 };
            Canvas.SetLeft(box,b.X/scale); Canvas.SetTop(box,b.Y/scale); readOverlay.Children.Add(box);
            if (readMode != ReadMode.Qr) continue;
            var badge = new TextBlock { Text = $" {i+1} ", Background = Brushes.MidnightBlue, Foreground = Brushes.White, FontSize = 12 };
            Canvas.SetLeft(badge,b.X/scale); Canvas.SetTop(badge,b.Y/scale); readOverlay.Children.Add(badge);
        }
    }

    internal void SelectRecognizedRange(int first, int last)
    {
        if (first < 0 || last < 0 || first >= readItems.Count || last >= readItems.Count) return;
        if (readFirst == first && readLast == last) return;
        readFirst = first; readLast = last;
        readText!.Text = string.Join(Environment.NewLine, readItems.Skip(Math.Min(first,last)).Take(Math.Abs(last-first)+1).Select(x=>x.Text));
        readText.Select(0,0);
        if (readMode == ReadMode.Qr)
        {
            syncingQr = true;
            try { qrChoices!.SelectedIndex = first; } finally { syncingQr = false; }
        }
        SyncReadingActions(); DrawReadBoxes(); RefreshLayout();
    }

    internal string SelectedRecognitionText() => readText is null ? "" :
        readText.SelectionLength > 0 ? readText.SelectedText : readText.Text;

    private void SyncReadingActions()
    {
        if (!recognitionOpen) return;
        bool any = readItems.Count > 0, selected = readFirst >= 0;
        copySelectedButton!.IsEnabled = selected;
        copyAllButton!.IsEnabled = any;
        readText!.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        qrChoices!.Visibility = any && readMode == ReadMode.Qr ? Visibility.Visible : Visibility.Collapsed;
        openLinkButton!.Visibility = Visibility.Collapsed;
        if (readMode == ReadMode.Qr && selected && TryQrWebUri(readItems[readFirst].Text, out var url))
        {
            openLinkButton.Content = $"打开 {url.IdnHost}";
            openLinkButton.ToolTip = url.AbsoluteUri;
            openLinkButton.Visibility = Visibility.Visible;
        }
    }

    internal static bool TryQrWebUri(string input, out Uri uri)
    {
        uri = null!;
        if (input.Length > 8192 || input.Any(c=>char.IsWhiteSpace(c) || char.IsControl(c) || char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format) ||
            input.Contains('\\') || !(input.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || input.StartsWith("http://", StringComparison.OrdinalIgnoreCase))) return false;
        if (!Uri.TryCreate(input, UriKind.Absolute, out var parsed) || string.IsNullOrWhiteSpace(parsed.Host) ||
            !string.IsNullOrEmpty(parsed.UserInfo) || parsed.IsFile || parsed.IsUnc) return false;
        try { _ = parsed.IdnHost; uri = parsed; return true; } catch (UriFormatException) { return false; }
    }

    private static string ShortQrLabel(string raw)
    {
        if (TryQrWebUri(raw, out var url)) return url.IdnHost;
        string preview = new(raw.Take(60).Select(c => char.IsControl(c) || char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format ? ' ' : c).ToArray());
        return raw.Length > 60 ? preview + "…" : preview;
    }

    private void OpenRecognizedUri()
    {
        if (readMode != ReadMode.Qr || readFirst < 0 || !TryQrWebUri(readItems[readFirst].Text, out var uri)) return;
        try { using var browser = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true, Verb = "open" }); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { SetReadingStatus("未能打开默认浏览器，可以复制地址。"); }
    }

    internal int RecognitionHit(Point point)
    {
        var output = session.OutputBounds;
        double x = windowBounds.X + point.X * scale - output.X;
        double y = windowBounds.Y + point.Y * scale - output.Y;
        for (int i=0;i<readItems.Count;i++)
            if (readItems[i].Bounds is { } b && x>=b.X && x<b.X+b.Width && y>=b.Y && y<b.Y+b.Height) return i;
        return -1;
    }

    private int DragLineAt(Point point)
    {
        int hit = RecognitionHit(point);
        if (hit >= 0) return hit;
        var output = session.OutputBounds;
        var x = windowBounds.X + point.X * scale - output.X;
        var y = windowBounds.Y + point.Y * scale - output.Y;
        double nearestDistance = double.PositiveInfinity;
        int nearest = -1;
        for (int i = 0; i < readItems.Count; i++)
        {
            if (readItems[i].Bounds is not { } b) continue;
            double dx = x - Math.Clamp(x, b.X, b.X + b.Width);
            double dy = y - Math.Clamp(y, b.Y, b.Y + b.Height);
            double distance = dx * dx + dy * dy;
            if (distance < nearestDistance) { nearest = i; nearestDistance = distance; }
        }
        return nearest;
    }

    private void RecognitionMouseDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        int i = RecognitionHit(e.GetPosition(this));
        if (i < 0) return;
        Keyboard.Focus(this);
        SelectRecognizedRange(i,i);
        if (readMode == ReadMode.Ocr) readDragging = CaptureMouse();
    }

    private void RecognitionMouseMove(MouseEventArgs e)
    {
        if (!readDragging)
        {
            bool overItem = !IsWithinToolbar(e.OriginalSource as DependencyObject) && RecognitionHit(e.GetPosition(this)) >= 0;
            Cursor = overItem ? (readMode == ReadMode.Ocr ? Cursors.IBeam : Cursors.Hand) : Cursors.Arrow;
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed) { EndRecognitionDrag(); return; }
        int i = DragLineAt(e.GetPosition(this));
        if (i >= 0 && i != readLast) SelectRecognizedRange(readFirst,i);
        e.Handled = true;
    }

    private void RecognitionMouseUp(MouseButtonEventArgs e)
    {
        if (!readDragging) return;
        int i = DragLineAt(e.GetPosition(this));
        if (i >= 0) SelectRecognizedRange(readFirst, i);
        EndRecognitionDrag();
        e.Handled = true;
    }

    private void EndRecognitionDrag()
    {
        bool captured = readDragging;
        readDragging = false;
        if (captured && IsMouseCaptured) ReleaseMouseCapture();
    }

    private void RecognitionKey(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { ExitRecognition(true); e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C)
        {
            e.Handled = true; _ = CopyRecognitionAsync(false);
        }
        if (readMode == ReadMode.Ocr && readItems.Count > 0 && readText?.IsKeyboardFocusWithin != true)
        {
            if (e.Key is Key.Up or Key.Down)
            {
                int next = Math.Clamp(readLast + (e.Key == Key.Up ? -1 : 1), 0, readItems.Count - 1);
                SelectRecognizedRange(Keyboard.Modifiers == ModifierKeys.Shift && readFirst >= 0 ? readFirst : next, next);
                e.Handled = true;
            }
            else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
            { SelectRecognizedRange(0, readItems.Count - 1); e.Handled = true; }
        }
        // Other keys may be used by the results text box, QR list or keyboard navigation.
        // Returning from the parent preview handler prevents quick-edit image shortcuts.
    }

    private async Task CopyRecognitionAsync(bool all)
    {
        var batch = readItems;
        string value = all ? string.Join(Environment.NewLine,readItems.Select(r=>r.Text)) : SelectedRecognitionText();
        if (value.Length == 0) { SetReadingStatus("请先选择要复制的文字，或点「复制全部」。"); return; }
        for (int attempt=0;attempt<4;attempt++)
        {
            if (!recognitionOpen || finished || !ReferenceEquals(batch, readItems)) return;
            try { Clipboard.SetText(value); SetReadingStatus("已复制文字。"); return; }
            catch (ExternalException) when (attempt < 3) { await Task.Delay(40); }
            catch (ExternalException) { SetReadingStatus("剪贴板正被占用，请再试一次。"); }
        }
    }
}
