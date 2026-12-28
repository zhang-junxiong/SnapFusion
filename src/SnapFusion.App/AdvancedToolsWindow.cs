using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App;

/// <summary>Explicit, ephemeral OCR/QR operations over an already composed image.</summary>
internal sealed partial class AdvancedToolsWindow : Window
{
    private const string ImageLimitMessage = "图片超过离线处理上限（16,777,216 像素，单边不超过 16,384）。请先裁剪需要识别的区域。";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly WorkerClient worker = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Func<BitmapSource, bool> pin;
    private readonly Func<BitmapSource, bool> useImage;
    private BitmapSource? input;
    private string? inputError;
    private const string OutdatedMessage = "工作台图像已更改，旧预览和识别结果已清除。请刷新为最新编辑图像。";
    private readonly Func<Action<BitmapSource>, CancellationToken, Task>? refreshSource;
    private readonly Button refresh = new() { Content = "刷新为最新编辑图像", HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock sourceLabel = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TabControl tabs = new();
    private readonly List<Button> sourceCommands = [];
    private bool sourceOutdated, usingSource;
    internal Func<BitmapSource, string, CancellationToken, Task<IReadOnlyList<RecognitionItem>>> OcrReader { get; set; } = LocalRecognitionService.RecognizeTextAsync;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 12, 8) };
    private readonly TextBox ocrText = ResultBox("可编辑的 OCR 识别结果", false);
    private readonly ComboBox ocrLanguage = new() { MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBox decodedText = ResultBox("二维码识别结果（纯文本）", true);
    private readonly TextBox qrText = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 96, MaxLength = 2000 };
    private readonly TextBlock byteCount = new() { Margin = new Thickness(0, 4, 0, 8) };
    private readonly Image qrPreview = new() { Stretch = Stretch.Uniform, MaxWidth = 360, MaxHeight = 360 };
    private readonly Image sourcePreview = new() { Stretch = Stretch.Uniform };
    private readonly List<Button> commands = [];
    private readonly List<Button> qrOutputCommands = [];
    private readonly Button cancel;
    private Button? copyOcr;
    private Button? copyDecoded;
    private BitmapSource? generated;
    private CancellationTokenSource? operation;
    private bool busy;
    private bool closed;

    internal Task PendingOperation { get; private set; } = Task.CompletedTask;
    internal Task CleanupTask { get; private set; } = Task.CompletedTask;
    internal bool IsProcessing => busy;
    internal WindowWorkArea WorkAreaSizing { get; }

    public AdvancedToolsWindow(BitmapSource? image, Func<BitmapSource, bool> pin, Func<BitmapSource, bool> useImage,
        Func<Action<BitmapSource>, CancellationToken, Task>? refreshSource = null)
    {
        ArgumentNullException.ThrowIfNull(pin); ArgumentNullException.ThrowIfNull(useImage);
        this.pin = pin; this.useImage = useImage;
        this.refreshSource = refreshSource;
        SetSource(image);
        Title = "SnapFusion · 离线文字与二维码"; Width = 1080; Height = 800; MinWidth = 920; MinHeight = 640;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(status, "离线处理状态");
        AutomationProperties.SetName(qrText, "用于生成二维码的文本");
        AutomationProperties.SetName(qrPreview, "生成的二维码预览");
        AutomationProperties.SetName(sourcePreview, "待识别的合成图片");
        RenderOptions.SetBitmapScalingMode(qrPreview, BitmapScalingMode.NearestNeighbor);

        var root = new DockPanel { Margin = new Thickness(20) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        header.Children.Add(UiLayout.PageTitle("离线文字与二维码"));
        var headerScroll = Scroll(header);
        DockPanel.SetDock(headerScroll, Dock.Top); root.Children.Add(headerScroll);
        var footer = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 12, 0, 0) };
        cancel = new Button { Content = "取消处理", IsEnabled = false, VerticalAlignment = VerticalAlignment.Center };
        cancel.Click += (_, _) => operation?.Cancel();
        var feedbackScroll = Scroll(status);
        DockPanel.SetDock(cancel, Dock.Right); footer.Children.Add(cancel); footer.Children.Add(feedbackScroll);
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        root.SizeChanged += (_, e) => { headerScroll.MaxHeight = e.NewSize.Height * .22; feedbackScroll.MaxHeight = e.NewSize.Height * .20; };

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70, GridUnitType.Star) });
        var sourcePanel = new DockPanel();
        DockPanel.SetDock(sourceLabel, Dock.Top); sourcePanel.Children.Add(sourceLabel);
        DockPanel.SetDock(refresh, Dock.Top); sourcePanel.Children.Add(refresh);
        refresh.Margin = new Thickness(0, 0, 0, 8);
        refresh.Click += async (_, _) => await StartOperationAsync(RefreshSourceAsync);
        var sourceFrame = UiLayout.Card(CreateOcrPreview(), new Thickness(8));
        var generatedFrame = new Border { Child = qrPreview, Background = Brushes.White, BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(1), Padding = new Thickness(8), CornerRadius = new CornerRadius(8), Visibility = Visibility.Collapsed };
        var imageHost = new Grid(); imageHost.Children.Add(sourceFrame); imageHost.Children.Add(generatedFrame); sourcePanel.Children.Add(imageHost);
        body.Children.Add(Scroll(sourcePanel));
        Grid.SetColumn(tabs, 2); body.Children.Add(tabs);
        tabs.SizeChanged += (_, e) =>
        {
            ocrText.MaxHeight = decodedText.MaxHeight = Math.Clamp(e.NewSize.Height - 210, 100, 360);
            qrPreview.MaxHeight = Math.Clamp(e.NewSize.Height - 64, 80, 360);
        };
        tabs.Items.Add(new TabItem { Header = "文字识别", Content = Scroll(CreateOcrPanel()) });
        tabs.Items.Add(new TabItem { Header = "二维码识别", Content = Scroll(CreateDecodePanel()) });
        tabs.Items.Add(new TabItem { Header = "二维码生成", Content = Scroll(CreateGeneratePanel()) });
        tabs.SelectionChanged += (_, _) =>
        {
            bool generating = tabs.SelectedIndex == 2;
            sourceFrame.Visibility = generating ? Visibility.Collapsed : Visibility.Visible;
            generatedFrame.Visibility = generating ? Visibility.Visible : Visibility.Collapsed;
            UpdateSourceLabel();
        };
        root.Children.Add(body); Content = root;
        WorkAreaSizing = new WindowWorkArea(this, _ => status.Text = "显示器工作区暂不可用，请手动调整窗口；处理结果已保留。");
        ocrText.TextChanged += (_, _) => { ClearOcrSelection(); UpdateControls(); };
        ocrText.SelectionChanged += (_, _) => DrawOcrSelection();
        decodedText.TextChanged += (_, _) => UpdateControls();
        qrText.TextChanged += (_, _) =>
        {
            generated = null; qrPreview.Source = null;
            UpdateByteCount(); UpdateControls();
        };
        Closed += (_, _) =>
        {
            closed = true; lifetime.Cancel(); operation?.Cancel(); worker.Dispose();
            generated = null; input = null; qrPreview.Source = null; sourcePreview.Source = null;
            ocrText.Clear(); decodedText.Clear(); qrText.Clear();
            CleanupTask = FinishClosedAsync();
        };
        status.Text = inputError ?? "就绪。";
        UpdateSourceLabel(); UpdateByteCount(); UpdateControls();
    }

    private void SetSource(BitmapSource? image)
    {
        SetOcrRegion(null);
        sourceOutdated = false;
        input = null;
        inputError = null;
        if (image is null) inputError = "当前没有图片。请先截图或导入图片。二维码生成可以直接使用。";
        else if (!LocalRecognitionService.CanRecognize(image.PixelWidth, image.PixelHeight))
            inputError = ImageLimitMessage;
        else
        {
            input = image.IsFrozen ? image : image.CloneCurrentValue();
            if (!input.IsFrozen) input.Freeze();
        }
        sourcePreview.Source = input;
        previewPixels.Width = input?.PixelWidth ?? 1;
        previewPixels.Height = input?.PixelHeight ?? 1;
    }

    internal void InvalidateSource()
    {
        if (closed) return;
        SetOcrRegion(null);
        if (usingSource) operation?.Cancel();
        sourceOutdated = true;
        input = null;
        inputError = OutdatedMessage;
        sourcePreview.Source = null;
        ClearSourceResults();
        status.Text = OutdatedMessage;
        UpdateSourceLabel(); UpdateControls();
    }

    private void ClearSourceResults()
    {
        // Changing the source also expires text stored in the WPF undo buffers.
        ocrText.IsUndoEnabled = decodedText.IsUndoEnabled = false;
        ocrText.Clear(); decodedText.Clear();
        ocrText.IsUndoEnabled = true;
        ClearOcrSelection();
    }

    private void UpdateSourceLabel()
    {
        bool generating = tabs.SelectedIndex == 2;
        sourceLabel.Text = generating ? "二维码预览" : input is null ? inputError : $"待识别图片 · {input.PixelWidth} × {input.PixelHeight}";
        refresh.Visibility = !generating && refreshSource is not null ? Visibility.Visible : Visibility.Collapsed;
        lineOverlay.Visibility = tabs.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RefreshSourceAsync(CancellationToken token)
    {
        if (refreshSource is null) return;
        try
        {
            await refreshSource(image =>
            {
                token.ThrowIfCancellationRequested();
                ClearSourceResults();
                SetSource(image);
                UpdateSourceLabel();
                status.Text = inputError ?? "已载入最新编辑图像。请重新识别。";
            }, token);
        }
        catch (InvalidOperationException) { status.Text = "未取得最新编辑图像，请完成编辑后刷新重试。"; }
    }

    private UIElement CreateOcrPanel()
    {
        var panel = new DockPanel { Margin = new Thickness(14) };
        var heading = new StackPanel();
        heading.Children.Add(new TextBlock { Text = "离线语言包", FontWeight = FontWeights.SemiBold });
        var description = UiLayout.Caption("请核对识别结果后复制。"); description.Margin = new Thickness(0, 6, 0, 8); heading.Children.Add(description);
        AutomationProperties.SetName(ocrLanguage, "OCR语言包");
        ocrLanguage.Items.Add(new ComboBoxItem { Content = "中文与英文（内置混合模型）", Tag = "zh-Hans+en" });
        ocrLanguage.Items.Add(new ComboBoxItem { Content = "English（英语）", Tag = "en" });
        ocrLanguage.Items.Add(new ComboBoxItem { Content = "Deutsch（德语）", Tag = "de" });
        ocrLanguage.SelectedIndex = 0;
        ocrLanguage.SelectionChanged += (_, _) => { if (!busy) { ocrText.Clear(); status.Text = "语言包已切换，点击开始文字识别重新处理。"; } };
        heading.Children.Add(new Label { Content = "识别语言", Target = ocrLanguage }); heading.Children.Add(ocrLanguage);
        var buttons = new WrapPanel();
        AddCommand(buttons, "开始文字识别", RecognizeAsync, usesSource: true).Style = UiTheme.Style("PrimaryButton");
        copyOcr = AddCommand(buttons, "复制文字结果", token => CopyTextAsync(ocrText.Text, token), usesSource: true);
        buttons.Children.Add(chooseOcrArea); buttons.Children.Add(wholeImage);
        heading.Children.Add(buttons); heading.Children.Add(new Label { Content = "识别结果（可编辑）", Target = ocrText });
        DockPanel.SetDock(heading, Dock.Top); panel.Children.Add(heading); panel.Children.Add(ocrText);
        return panel;
    }

    private UIElement CreateDecodePanel()
    {
        var panel = new DockPanel { Margin = new Thickness(14) };
        var heading = new StackPanel();
        heading.Children.Add(new TextBlock { Text = "识别当前图片内的二维码", FontWeight = FontWeights.SemiBold });
        heading.Children.Add(new TextBlock { Text = "结果仅显示为文本，不会自动打开。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 12) });
        var buttons = new WrapPanel();
        AddCommand(buttons, "识别二维码", DecodeAsync, usesSource: true).Style = UiTheme.Style("PrimaryButton");
        copyDecoded = AddCommand(buttons, "复制二维码文本", token => CopyTextAsync(decodedText.Text, token), usesSource: true);
        heading.Children.Add(buttons); heading.Children.Add(new Label { Content = "二维码文本", Target = decodedText });
        DockPanel.SetDock(heading, Dock.Top); panel.Children.Add(heading); panel.Children.Add(decodedText);
        return panel;
    }

    private UIElement CreateGeneratePanel()
    {
        var panel = new DockPanel { Margin = new Thickness(14) };
        var editor = new StackPanel();
        editor.Children.Add(new Label { Content = "二维码内容", Target = qrText }); editor.Children.Add(qrText); editor.Children.Add(byteCount);
        var create = new WrapPanel(); AddCommand(create, "生成二维码", GenerateAsync).Style = UiTheme.Style("PrimaryButton"); editor.Children.Add(create);
        DockPanel.SetDock(editor, Dock.Top); panel.Children.Add(editor);
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        qrOutputCommands.Add(AddCommand(actions, "复制二维码图片", async token =>
        {
            if (generated is not { } bitmap) return; token.ThrowIfCancellationRequested();
            await ImageTransfer.CopyAsync(bitmap, token); status.Text = "二维码图片已复制。";
        }));
        qrOutputCommands.Add(AddCommand(actions, "保存二维码…", SaveGeneratedAsync));
        qrOutputCommands.Add(AddCommand(actions, "贴出二维码", token =>
        {
            token.ThrowIfCancellationRequested();
            if (generated is { } bitmap)
            {
                bool delivered = pin(bitmap);
                if (!closed) status.Text = delivered ? "二维码已贴出。" : "未创建贴图，二维码仍保留，可重试。";
            }
            return Task.CompletedTask;
        }));
        qrOutputCommands.Add(AddCommand(actions, "二维码回到编辑器", token =>
        {
            token.ThrowIfCancellationRequested();
            if (generated is { } bitmap)
            {
                bool delivered = useImage(bitmap);
                if (!closed) status.Text = delivered ? "二维码已打开到编辑器。" : "尚未替换编辑器图片，二维码仍保留，可重试。";
            }
            return Task.CompletedTask;
        }));
        DockPanel.SetDock(actions, Dock.Bottom); panel.Children.Add(actions);
        panel.LastChildFill = false;
        return panel;
    }

    private Button AddCommand(Panel panel, string label, Func<CancellationToken, Task> action, bool usesSource = false)
    {
        var button = new Button { Content = label };
        button.Click += async (_, _) => await StartOperationAsync(action, usesSource);
        if (usesSource) sourceCommands.Add(button);
        commands.Add(button); panel.Children.Add(button); return button;
    }

    private Task StartOperationAsync(Func<CancellationToken, Task> action, bool usesSource = false)
    {
        if (closed || busy || (usesSource && sourceOutdated)) return Task.CompletedTask;
        usingSource = usesSource;
        return RegisteredUiOperation.Start(task => PendingOperation = task, () => RunAsync(action));
    }

    private async Task FinishClosedAsync()
    {
        // Leave Closed handlers; the operation is already registered before any nested picker runs.
        await Dispatcher.Yield();
        try { await PendingOperation; }
        finally { lifetime.Dispose(); }
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (closed || busy) return;
        busy = true; operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); UpdateControls();
        try { await action(operation.Token); }
        catch (OperationCanceledException) { if (!closed) status.Text = usingSource && sourceOutdated ? OutdatedMessage : "处理已取消。"; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!closed) status.Text = error switch
            {
                TimeoutException => "处理超时，任务已终止。可以缩小图片后重试。",
                FileNotFoundException => "离线处理组件缺失，请重新解压完整便携包。",
                _ => UiErrors.Describe(error)
            };
        }
        finally { operation.Dispose(); operation = null; busy = usingSource = false; if (!closed) UpdateControls(); }
    }

    private bool RequireInput()
    {
        if (input is not null) return true;
        status.Text = inputError ?? "当前没有可识别的图片。"; return false;
    }

    private async Task RecognizeAsync(CancellationToken token)
    {
        if (!RequireInput()) return;
        ocrText.Clear();
        var area = ocrRegion;
        BitmapSource target = input!;
        if (area is { } selected)
        {
            var region = new CroppedBitmap(target, selected);
            region.Freeze(); target = region;
        }
        status.Text = LocalRecognitionService.IsLong(target) ? "正在本机分段识别长图，可随时取消…" : "正在本机识别文字…首次加载模型可能需要几秒。";
        string language = (ocrLanguage.SelectedItem as ComboBoxItem)?.Tag as string ?? "zh-Hans+en";
        IReadOnlyList<RecognitionItem> result;
        try { result = await OcrReader(target, language, token); }
        catch (InvalidOperationException error)
        {
            token.ThrowIfCancellationRequested();
            status.Text = error.Message;
            return;
        }
        token.ThrowIfCancellationRequested();
        ocrText.Text = string.Join(Environment.NewLine, result.Select(line => line.Text));
        SetOcrSelection(area is not { } origin ? result : result.Select(item => item.Bounds is { } b ?
            item with { Bounds = new Int32Rect(b.X + origin.X, b.Y + origin.Y, b.Width, b.Height) } : item).ToArray());
        status.Text = string.IsNullOrWhiteSpace(ocrText.Text) ? "未识别到文字。请检查图片清晰度或裁剪文字区域后重试。" : "文字识别完成。点击预览中的文字可选中对应行，也可直接编辑结果。";
    }

    private async Task DecodeAsync(CancellationToken token)
    {
        if (!RequireInput()) return;
        if (LocalRecognitionService.NeedsSlices(input!.PixelWidth, input.PixelHeight)) { status.Text = ImageLimitMessage; return; }
        decodedText.Clear(); status.Text = "正在本机识别二维码…";
        var packet = await RunImageAsync(WorkerOperation.DecodeQr, token);
        token.ThrowIfCancellationRequested();
        if (!Accept(packet.Message)) return;
        decodedText.Text = string.Join(Environment.NewLine + Environment.NewLine, packet.Message.QrTexts ?? []);
        status.Text = packet.Message.QrTexts is { Count: > 0 } texts ? $"已识别 {texts.Count} 个二维码。内容仅以纯文本显示。" : "当前图片中未找到二维码。";
    }

    private async Task<WorkerPacket<WorkerResponse>> RunImageAsync(WorkerOperation kind, CancellationToken token)
    {
        var source = input ?? throw new InvalidOperationException();
        string language = (ocrLanguage.SelectedItem as ComboBoxItem)?.Tag as string ?? "zh-Hans+en";
        byte[] pixels = await Task.Run(() => CopyBgra(source, token), token);
        try
        {
            var packet = await worker.RunAsync(new WorkerRequest(kind, source.PixelWidth, source.PixelHeight, Language: language), pixels, token);
            token.ThrowIfCancellationRequested(); return packet;
        }
        finally { CryptographicOperations.ZeroMemory(pixels); }
    }

    private async Task GenerateAsync(CancellationToken token)
    {
        string text = qrText.Text;
        if (!TryByteCount(text, out int bytes) || bytes > 2000 || string.IsNullOrWhiteSpace(text))
        { status.Text = "请输入有效的二维码内容，最多 2000 个 UTF-8 字节（中文通常每字 3 字节）。"; return; }
        generated = null; qrPreview.Source = null; status.Text = "正在本机生成二维码…";
        var packet = await worker.RunAsync(new WorkerRequest(WorkerOperation.GenerateQr, Text: text), ReadOnlyMemory<byte>.Empty, token);
        try
        {
            token.ThrowIfCancellationRequested(); if (!Accept(packet.Message)) return;
            WorkerWire.ValidateImage(packet.Message.Width, packet.Message.Height, packet.Pixels.Length);
            generated = BitmapSource.Create(packet.Message.Width, packet.Message.Height, 96, 96, PixelFormats.Bgra32, null, packet.Pixels, checked(packet.Message.Width * 4));
            generated.Freeze(); qrPreview.Source = generated;
            status.Text = "二维码已生成，可复制图片、保存、贴图或回到编辑器。";
        }
        finally { CryptographicOperations.ZeroMemory(packet.Pixels); }
    }

    private bool Accept(WorkerResponse result)
    {
        if (result.Success) return true;
        status.Text = result.ErrorCode switch
        {
            "InvalidInput" => "图片或文本无效或超过处理上限，请裁剪图片或减少文本后重试。",
            "UnsupportedLanguage" => "此识别语言不可用，请从列表中选择随应用提供的语言包。",
            "ModelUnavailable" => "本地识别模型缺失或损坏，请重新解压完整便携包。",
            "RuntimeUnavailable" => "此语言包的运行库不可用。请按使用说明检查 Microsoft VC++ x64 运行库，或选择内置中英模型。",
            "MemoryLimit" => "图片处理超过内存上限，请裁剪图片后重试。",
            "RecognitionFailed" => "文字识别未完成，请检查图片清晰度或裁剪后重试。",
            _ => "本次离线处理未完成，可以重试。"
        };
        return false;
    }

    private Task SaveGeneratedAsync(CancellationToken token) => SaveGeneratedImageAsync(() =>
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "PNG 图片|*.png", DefaultExt = ".png", AddExtension = true, FileName = $"SnapFusion-QR-{DateTime.Now:yyyyMMdd-HHmmss}.png", OverwritePrompt = true };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }, token);

    internal Task SaveGeneratedToAsync(Func<string?> chooseFile, Func<BitmapSource, string, CancellationToken, Task>? save = null)
    {
        ArgumentNullException.ThrowIfNull(chooseFile);
        return StartOperationAsync(token => SaveGeneratedImageAsync(chooseFile, token, save));
    }

    private async Task SaveGeneratedImageAsync(Func<string?> chooseFile, CancellationToken token, Func<BitmapSource, string, CancellationToken, Task>? save = null)
    {
        if (generated is not { } bitmap) return;
        try
        {
            string? path = chooseFile();
            token.ThrowIfCancellationRequested();
            if (path is null) { status.Text = "已取消保存，二维码仍保留。"; return; }
            status.Text = "正在保存二维码图片…";
            await (save ?? ImageTransfer.SaveAsync)(bitmap, path, token);
            if (!closed) status.Text = "二维码图片已保存。";
        }
        catch (OperationCanceledException)
        { if (!closed) status.Text = "已取消保存，二维码仍保留。"; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!closed)
            {
                string message = error is UnauthorizedAccessException
                    ? "无法写入或替换文件，请检查权限、只读属性和文件是否被占用。"
                    : UiErrors.Describe(error);
                status.Text = message + " 二维码仍保留，可重新保存。";
            }
        }
    }

    private async Task CopyTextAsync(string text, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { Clipboard.SetText(text); status.Text = "文本已复制。"; return; }
            catch (COMException) when (attempt < 4) { await Task.Delay(40 * (attempt + 1), token); }
        }
    }

    private void UpdateControls()
    {
        chooseOcrArea.IsEnabled = !busy && !closed && input is not null;
        wholeImage.IsEnabled = chooseOcrArea.IsEnabled && ocrRegion.HasValue;
        foreach (var button in commands) button.IsEnabled = !closed && !busy;
        foreach (var button in qrOutputCommands) button.IsEnabled = !closed && !busy && generated is not null;
        if (sourceOutdated) foreach (var button in sourceCommands) button.IsEnabled = false;
        if (copyOcr is not null) copyOcr.IsEnabled = !sourceOutdated && !closed && !busy && !string.IsNullOrWhiteSpace(ocrText.Text);
        if (copyDecoded is not null) copyDecoded.IsEnabled = !sourceOutdated && !closed && !busy && !string.IsNullOrWhiteSpace(decodedText.Text);
        refresh.IsEnabled = !closed && !busy;
        qrText.IsEnabled = !closed && !busy; ocrText.IsReadOnly = busy || sourceOutdated;
        ocrLanguage.IsEnabled = !closed && !busy;
        cancel.IsEnabled = !closed && busy;
    }

    private void UpdateByteCount() => byteCount.Text = TryByteCount(qrText.Text, out int bytes)
        ? $"{bytes} / 2000 UTF-8 字节" : "文本包含无效字符，请修改后重试。";

    private static bool TryByteCount(string text, out int count)
    {
        try { count = StrictUtf8.GetByteCount(text); return true; }
        catch (EncoderFallbackException) { count = 0; return false; }
    }

    private static byte[] CopyBgra(BitmapSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        BitmapSource converted = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int stride = checked(source.PixelWidth * 4);
        var pixels = new byte[checked(stride * source.PixelHeight)];
        try { converted.CopyPixels(pixels, stride, 0); token.ThrowIfCancellationRequested(); return pixels; }
        catch { CryptographicOperations.ZeroMemory(pixels); throw; }
    }

    private static TextBox ResultBox(string name, bool readOnly)
    {
        var box = new TextBox { AcceptsReturn = true, AcceptsTab = true, IsReadOnly = readOnly, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MinHeight = 100 };
        AutomationProperties.SetName(box, name); return box;
    }

    private static ScrollViewer Scroll(UIElement content) => new()
    { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
}
