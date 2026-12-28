using System.Data;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using SnapFusion.App.Services;

namespace SnapFusion.App;

internal sealed partial class ScreenshotAiReviewWindow
{
    private readonly TextBlock inputSummary = UiLayout.Caption("");
    private readonly Button resize = new() { Content = "按比例缩小后重新预览", HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button hideText = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 0, 0) };
    private readonly Button attachment = new() { Content = "整理问题附件…", Margin = new(0, 2, 0, 2) };
    private readonly CheckBox textIds = new() { Content = "保留前导零和长编号", VerticalAlignment = VerticalAlignment.Center };
    private DataGrid? table;
    private DataTable? rows;
    private readonly List<(ScrollViewer View, CheckBox Original)> imageViewers = [];

    private void SizePreviews()
    {
        double reserved = kind == ScreenshotAiTask.Compare ? 90 : 48;
        foreach (var (view, original) in imageViewers)
            view.Height = original.IsChecked == true ? 180 : Math.Clamp(sourcePanel.ActualHeight - reserved, 70, 162);
    }

    private void ArrangeReview()
    {
        bool compact = ActualHeight is > 0 and < 550;
        bool showInput = !compact || !hasAnswer || !showingAnswer;
        bool showResult = hasAnswer && (!compact || showingAnswer);
        switchPane.Visibility = compact && hasAnswer ? Visibility.Visible : Visibility.Collapsed;
        switchPane.Content = showInput ? "查看结果" : "核对输入";
        sourcePanel.Visibility = showInput ? Visibility.Visible : Visibility.Collapsed;
        body.RowDefinitions[0].Height = showInput ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
        body.RowDefinitions[2].Height = showResult ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        foreach (UIElement child in body.Children)
            if (Grid.GetRow(child) > 0 && !(table is not null && child == result))
                child.Visibility = showResult ? Visibility.Visible : Visibility.Collapsed;
        SizePreviews();
    }
    private static readonly Regex PersonalFields = new(
        @"[A-Z]:\\[^\s""<>|，。；]+|[\w.%+-]+@[\w.-]+\.[a-z]{2,}|\b(?:S/N|SN|Serial(?: Number)?|用户名|序列号)\s*[:：=]\s*[\w.-]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private void AddTextReview(Panel input)
    {
        if (kind is not (ScreenshotAiTask.DefectDraft or ScreenshotAiTask.Translate)) return;
        input.Children.Add(hideText);
        hideText.Click += (_, _) =>
        {
            sourceText.Text = PersonalFields.Replace(sourceText.Text, "[已隐藏]");
            feedback.Text = current is null ? "已隐藏文字中的匹配项。请核对后再发送。" :
                "只修改了文字。图片中可能还有相同内容，请返回截图打码后再发送。";
        };
    }

    private void AddResultActions(Panel actions)
    {
        AutomationProperties.SetLiveSetting(inputSummary, AutomationLiveSetting.Polite);
        if (kind == ScreenshotAiTask.Table) actions.Children.Add(textIds);
        if (kind != ScreenshotAiTask.DefectDraft) return;
        result.IsReadOnly = false;
        result.TextChanged += (_, _) => UpdateAttachment();
        actions.Children.Add(attachment);
        attachment.Click += (_, _) =>
        {
            if (current is null || !attachment.IsEnabled || closed || epoch != workspace.Epoch) return;
            var dialog = new BugAttachmentWindow(current.Preview, initialNotes: result.Text) { Owner = this };
            dialog.ShowDialog();
        };
    }

    private void UpdateAttachment()
    {
        bool tooLong = result.Text.Length > BugAttachmentExport.MaximumNoteCharacters;
        attachment.IsEnabled = pending is null && localOcr is null && !loading && !closed &&
            current is not null && !string.IsNullOrWhiteSpace(result.Text) && !tooLong;
        attachment.ToolTip = tooLong ? "请将草稿精简到 10,000 字以内" : "核对当前图片和草稿后，可在本机导出 ZIP";
        copy.IsEnabled = pending is null && !loading && result.Text.Length > 0;
    }

    private bool UpdateScope(bool available)
    {
        long bytes = (current?.Png.Length ?? 0L) + (before?.Png.Length ?? 0L);
        bool tooBig = bytes > ScreenshotAiClient.MaxCombinedImageBytes ||
            current?.Png.Length > ScreenshotAiClient.MaxImageBytes || before?.Png.Length > ScreenshotAiClient.MaxImageBytes;
        int length = kind is ScreenshotAiTask.Translate or ScreenshotAiTask.DefectDraft ? sourceText.Text.Length : 0;
        bool tooLong = length > ScreenshotAiClient.MaxTextChars;
        var parts = new List<string>();
        if (current is not null) parts.Add($"图片 {bytes / 1048576d:F2} / {(kind == ScreenshotAiTask.Compare ? 14 : 8)} MiB");
        if (kind is ScreenshotAiTask.Translate or ScreenshotAiTask.DefectDraft)
        {
            parts.Add($"文字 {length:N0} / {ScreenshotAiClient.MaxTextChars:N0}");
            int hits = tooLong ? 0 : PersonalFields.Count(sourceText.Text);
            hideText.Visibility = hits > 0 ? Visibility.Visible : Visibility.Collapsed;
            hideText.Content = $"隐藏文字中的路径、邮箱或编号（{hits} 处）";
            hideText.IsEnabled = available;
        }
        if (tooLong) parts.Add("文字超限，请精简后发送");
        if (tooBig) parts.Add("图片超限，请缩小后再确认");
        inputSummary.Text = string.Join(" · ", parts);
        inputSummary.SetResourceReference(TextBlock.ForegroundProperty, tooBig || tooLong ? "DangerBrush" : "MutedForegroundBrush");
        resize.Visibility = tooBig ? Visibility.Visible : Visibility.Collapsed;
        resize.IsEnabled = available;
        result.IsReadOnly = kind != ScreenshotAiTask.DefectDraft || !available;
        if (table is not null) table.IsEnabled = available;
        evidencePicker.IsEnabled = available;
        if (kind == ScreenshotAiTask.DefectDraft) UpdateAttachment();
        return !tooLong && !tooBig;
    }

    private async Task ReduceAsync()
    {
        if (closed || loading || pending is not null || current is null) return;
        loading = true; UpdateButtons();
        var token = lifetime.Token;
        try
        {
            var reduced = await ScreenshotAiPicture.ReduceAsync(current.Preview, token);
            var left = before is null ? null : await ScreenshotAiPicture.ReduceAsync(before.Preview, token);
            token.ThrowIfCancellationRequested();
            current = reduced; before = left;
            evidencePicker.Content = null; evidencePicker.Visibility = Visibility.Collapsed;
            ResetResult(); DrawPictures();
            feedback.Text = "已缩小本次发送副本，请再次核对预览图。";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (!closed) feedback.Text = "无法缩小图片，请重新框选。尚未发送。"; }
        finally { loading = false; if (!closed) UpdateButtons(); }
    }

    private void ConfigureResult(Grid host, Label label)
    {
        if (kind == ScreenshotAiTask.DefectDraft) label.Content = "缺陷草稿（可编辑，核对后整理附件）";
        if (kind != ScreenshotAiTask.Table) return;
        result.Visibility = Visibility.Collapsed;
        table = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
            MinColumnWidth = 96, ColumnWidth = new DataGridLength(1,DataGridLengthUnitType.Star), RowHeight = 30,
            CanUserSortColumns = false, CanUserReorderColumns = false, EnableColumnVirtualization = true };
        UiLayout.ApplyTableTheme(table);
        AutomationProperties.SetName(table,"AI 表格结果");
        label.Content = "表格结果 · 双击校正，注意核对空格、列位置和不清晰内容";
        label.Target = table;
        Grid.SetRow(table, 2);
        host.Children.Add(table);
    }

    private void ClearTable()
    {
        if (table is null) return;
        table.ItemsSource = null; table.Columns.Clear(); rows = null;
    }

    private void ShowAnswer(string value)
    {
        if (table is not null)
        {
            var parsed = value.Split("\r\n", StringSplitOptions.None).Select(row => row.Split('\t')).ToArray();
            var data = new DataTable { Locale = CultureInfo.InvariantCulture };
            int width = parsed.Max(row => row.Length);
            for (int col = 0; col < width; col++) data.Columns.Add("C" + col, typeof(string));
            foreach (var row in parsed) data.Rows.Add(row);
            ClearTable();
            rows = data;
            for (int col = 0; col < width; col++)
                table.Columns.Add(new DataGridTextColumn { Header = (col + 1).ToString(CultureInfo.InvariantCulture),
                    Binding = new Binding($"[C{col}]") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged } });
            table.ItemsSource = data.DefaultView;
        }
        result.Text = value; hasAnswer = showingAnswer = true; ArrangeReview();
    }

    internal string ResultForCopy()
    {
        if (rows is null || table is null) return result.Text;
        table.CommitEdit(DataGridEditingUnit.Cell, true);
        table.CommitEdit(DataGridEditingUnit.Row, true);
        return LocalTableLayout.ToTsv(rows.Rows.Cast<DataRow>().Select(r => r.ItemArray.Select(c => c as string ?? "")),
            textIds.IsChecked == true);
    }

    private void CopyResult()
    {
        if (!copy.IsEnabled) return;
        try { Clipboard.SetText(ResultForCopy(), TextDataFormat.UnicodeText); feedback.Text = "已复制。"; }
        catch (ExternalException) { feedback.Text = "剪贴板正在使用，请再点一次复制。"; }
    }
}
