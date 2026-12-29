using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using SnapFusion.App.Services;

namespace SnapFusion.App;

internal sealed partial class ScreenshotAiReviewWindow
{
    private ComboBox? servicePicker, targetPicker;
    private TextBox? localModel;
    private StackPanel? localSettings;
    private Button? bilingual, onImage;
    private string? overlaySource;
    private int overlayCount;
    internal string[]? OverlayLines { get; private set; }
    private TranslationService SelectedService => (TranslationService)(servicePicker?.SelectedIndex ?? 0);
    private TranslationChoice CurrentChoice => new(SelectedService, (TranslationTarget)targetPicker!.SelectedIndex,
        SelectedService == TranslationService.OpenAi ? "" : localModel!.Text.Trim());
    private string SendCaption => SelectedService == TranslationService.OpenAi ? "确认发送到 OpenAI" : "确认发送到本机";

    internal void EnableOverlay(string original, int count)
    {
        overlaySource = original;
        overlayCount = count;
        UpdateButtons();
    }

    private void ConfigureTranslation(Panel input, Panel actions)
    {
        var choice = workspace.LastTranslation ?? new TranslationChoice(
            workspace.Available ? TranslationService.OpenAi : TranslationService.Ollama, TranslationTarget.Chinese, "");
        result.VerticalContentAlignment = VerticalAlignment.Top;
        sourceText.VerticalContentAlignment = VerticalAlignment.Top;
        var options = new WrapPanel { Margin = new(0, 2, 0, 8) };
        servicePicker = new ComboBox { MinWidth = 168, SelectedIndex = -1 };
        servicePicker.Items.Add(new ComboBoxItem { Content = "OpenAI", IsEnabled = workspace.Available });
        servicePicker.Items.Add(new ComboBoxItem { Content = "本机 · Ollama" });
        servicePicker.Items.Add(new ComboBoxItem { Content = "本机 · LM Studio" });
        servicePicker.SelectedIndex = (int)choice.Service;
        targetPicker = new ComboBox { MinWidth = 110, ItemsSource = Enum.GetValues<TranslationTarget>()
            .Select(TranslationChoice.Language).ToArray(), SelectedIndex = (int)choice.Target };
        AutomationProperties.SetName(servicePicker, "翻译服务");
        AutomationProperties.SetName(targetPicker, "目标语言");
        options.Children.Add(new Label { Content = "服务", Target = servicePicker, VerticalAlignment = VerticalAlignment.Center, Margin = new(0,0,7,0) });
        options.Children.Add(servicePicker);
        options.Children.Add(new Label { Content = "译为", Target = targetPicker, VerticalAlignment = VerticalAlignment.Center, Margin = new(14,0,7,0) });
        options.Children.Add(targetPicker);
        input.Children.Add(options);
        localSettings = new StackPanel { Margin = new(0,2,0,10) };
        localModel = new TextBox { Text = choice.Model, MaxLength = 160, Height = 34, Padding = new(8,3,8,3), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(localModel, "本机模型名称");
        localSettings.Children.Add(new Label { Content = "本机已加载的模型名称", Target = localModel });
        localSettings.Children.Add(UiLayout.Caption("仅连接本机端口，失败不转发。请自行确认所选模型的运行位置和数据处理方式。"));
        input.Children.Add(localSettings);
        bilingual = new Button { Content = "双语对照", Margin = new(0,2,8,0) };
        onImage = new Button { Content = "在图上看", Margin = new(0,2,8,0) };
        actions.Children.Add(bilingual); actions.Children.Add(onImage);
        bilingual.Click += (_, _) => ShowBilingual();
        onImage.Click += (_, _) =>
        {
            if (!onImage.IsEnabled || pending is not null || closed || !workspace.CanTranslate || workspace.Epoch != epoch) return;
            OverlayLines = SplitLines(result.Text);
            Close();
        };
        servicePicker.SelectionChanged += (_, _) => { ResetResult(); UpdateButtons(); };
        targetPicker.SelectionChanged += (_, _) => { ResetResult(); UpdateButtons(); };
        localModel.TextChanged += (_, _) => { ResetResult(); UpdateButtons(); };
        send.Content = SendCaption;
    }

    private void UpdateTranslation(bool available)
    {
        var choice = CurrentChoice;
        bool local = choice.Service != TranslationService.OpenAi;
        servicePicker!.IsEnabled = targetPicker!.IsEnabled = available;
        localSettings!.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        localModel!.IsReadOnly = !available;
        if (local && !localSettings.Children.Contains(localModel)) localSettings.Children.Insert(1, localModel);
        if (!local) localSettings.Children.Remove(localModel);
        if (local)
            ((Label)localSettings.Children[0]).Content =
                $"本机已加载的模型名称 · 127.0.0.1:{(choice.Service == TranslationService.Ollama ? 11434 : 1234)}";
        send.IsEnabled &= workspace.CanTranslate && workspace.Epoch == epoch &&
            (local ? TranslationChoice.ValidModel(choice.Model) : workspace.Available);
        bilingual!.Visibility = hasAnswer ? Visibility.Visible : Visibility.Collapsed;
        bilingual.IsEnabled = hasAnswer && available;
        onImage!.Visibility = hasAnswer && overlaySource is not null ? Visibility.Visible : Visibility.Collapsed;
        onImage.IsEnabled = available && hasAnswer && sourceText.Text == overlaySource &&
            SplitLines(result.Text).Length == overlayCount && overlayCount > 0;
        onImage.ToolTip = onImage.IsEnabled ? "仅在图上预览译文，不改变截图" : "原文已校正或行数不一致，请使用双语对照。";
        ToolTipService.SetShowOnDisabled(onImage, true);
    }

    internal static string[] SplitLines(string text) => text.ReplaceLineEndings("\n").Split('\n');
    internal static (string Source, string Target)[] Pairs(string source, string translated)
    {
        var original = SplitLines(source);
        var answer = SplitLines(translated);
        // Only pair lines one-to-one when both sides describe the same number of lines.
        if (original.Length != answer.Length) return [(source, translated)];
        return original.Zip(answer, (s,t) => (s,t)).ToArray();
    }

    private void ShowBilingual()
    {
        if (!hasAnswer || closed || pending is not null || !workspace.CanTranslate || workspace.Epoch != epoch) return;
        var pairs = Pairs(sourceText.Text, result.Text);
        var dialog = new Window { Title = "SnapFusion · 双语对照", Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(920, SystemParameters.WorkArea.Width), Height = Math.Min(610, SystemParameters.WorkArea.Height),
            MinHeight = 280, MinWidth = 420 };
        var root = new DockPanel { Margin = new(14) };
        dialog.Content = root;
        var buttons = new WrapPanel { Margin = new(0,8,0,0) };
        DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        var notice = UiLayout.Caption("原文与译文可分别选择复制。行数不一致时整段对照。");
        DockPanel.SetDock(notice,Dock.Top); root.Children.Add(notice);
        void AddCopy(string label, string value)
        {
            var button = new Button { Content = label, Margin = new(0,0,8,0) };
            buttons.Children.Add(button);
            button.Click += (_, _) =>
            {
                try { Clipboard.SetText(value); notice.Text = "已复制。"; }
                catch (ExternalException) { notice.Text = "剪贴板忙，请重试。"; }
            };
        }
        AddCopy("复制原文", sourceText.Text);
        AddCopy("复制双语", string.Join(Environment.NewLine + Environment.NewLine,
            pairs.Select(pair => pair.Source + Environment.NewLine + pair.Target)));
        AddCopy("复制译文", result.Text);
        buttons.Children.Add(new Button { Content = "关闭", IsCancel = true });
        var rows = new Grid();
        rows.ColumnDefinitions.Add(new()); rows.ColumnDefinitions.Add(new());
        // Bound visual count even for pasted logs with thousands of newline characters.
        if (pairs.Length > 128) pairs = [(sourceText.Text, result.Text)];
        foreach (var pair in pairs)
        {
            int index = rows.RowDefinitions.Count;
            rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            void Cell(int column, string value)
            {
                var cell = new TextBox { IsReadOnly = true, Text = value, TextWrapping = TextWrapping.Wrap,
                    Padding = new(8), Margin = new(2,3,2,3), IsUndoEnabled = false };
                AutomationProperties.SetName(cell, (column == 0 ? "原文 " : "译文 ") + (index + 1));
                Grid.SetRow(cell,index); Grid.SetColumn(cell,column); rows.Children.Add(cell);
            }
            Cell(0,pair.Source); Cell(1,pair.Target);
        }
        root.Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.ShowDialog();
    }
}
