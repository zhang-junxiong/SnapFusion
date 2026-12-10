using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SnapFusion.App.Services;
using SnapFusion.Compare;

namespace SnapFusion.App;

internal sealed partial class ComparisonWindow
{
    private readonly Button copyPair, exportPair;
    private Window? packageReview;
    private string packageNotes = "";
    private CancellationTokenSource? pairOperation;
    internal sealed record PackageDestination(string FileName, string Notes);

    private static BitmapSource ReviewedImage(Input input)
    {
        var image = BitmapSource.Create(input.Width, input.Height, 96, 96, PixelFormats.Bgra32, null, input.Pixels, checked(input.Width * 4));
        image.Freeze();
        return image;
    }

    private void SuspendPairReview()
    {
        pairOperation?.Cancel();
        if (packageReview?.IsVisible == true) packageReview.Close();
    }

    private async Task CopyPairAsync()
    {
        if (a is null || b is null || renderedOptions is null) return;
        using var cancelSource = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        exporting = pairOperation = cancelSource;
        UpdateControls();
        try
        {
            var sheet = ComparisonPackage.LabelPair(ReviewedImage(a), ReviewedImage(b), renderedOptions);
            await ImageTransfer.CopyAsync(sheet, cancelSource.Token);
            if (!closed) status.Text = "已复制标有修改前 A、修改后 B 的对比图。";
        }
        finally { exporting = pairOperation = null; }
    }

    internal Task SaveComparisonPackageToAsync(Func<ComparisonPackage, PackageDestination?> review) =>
        Run(() => ReviewPairAsync(review), refresh:false);

    private async Task ReviewPairAsync(Func<ComparisonPackage, PackageDestination?> review)
    {
        if (a is not { } first || b is not { } second || renderedOptions is not { } options) return;
        using var cancelSource = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        exporting = pairOperation = cancelSource;
        UpdateControls();
        var token = cancelSource.Token;
        try
        {
            status.Text = "正在准备缺陷包预览…";
            var difference = await CompareAsync(first, second, options with { Mode = ComparisonMode.Difference, PreviewEdge = 0 }, token);
            token.ThrowIfCancellationRequested();
            var package = new ComparisonPackage(ReviewedImage(first), ReviewedImage(second), difference.Image);
            var selected = review(package);
            token.ThrowIfCancellationRequested();
            if (selected is null) { status.Text = "已取消导出。"; return; }
            string destination = Path.GetFullPath(selected.FileName);
            if (string.Equals(destination, first.SourcePath, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(destination, second.SourcePath, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("COMPARE_SOURCE_DESTINATION");
            using var guardA = ProtectSource(first.SourcePath);
            using var guardB = ProtectSource(second.SourcePath);
            status.Text = "正在保存已预览的图片和备注…";
            await package.SaveAsync(destination, selected.Notes, token);
            if (!closed) status.Text = "已保存对比缺陷包。";
        }
        finally { exporting = pairOperation = null; }
    }

    private PackageDestination? ReviewPackage(ComparisonPackage package)
    {
        var dialog = new Window { Title = "预览对比缺陷包", Owner = this, Width = 720, Height = 610,
            MinWidth = 360, MinHeight = 360, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var body = new DockPanel { Margin = new Thickness(16) };
        dialog.Content = body;
        var footer = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);
        var notes = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 72,
            MaxLength = BugAttachmentExport.MaximumNoteCharacters, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = packageNotes };
        AutomationProperties.SetName(notes, "缺陷包备注");
        footer.Children.Add(new Label { Content = "问题说明 / 复现步骤（notes.txt）", Target = notes });
        footer.Children.Add(notes);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var cancelReview = new Button { Content = "取消", IsCancel = true, MinWidth = 72 };
        var confirm = new Button { Content = "选择 ZIP 保存位置…", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0) };
        confirm.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(cancelReview);
        buttons.Children.Add(confirm);
        footer.Children.Add(buttons);
        var description = UiLayout.Text("预览将保存的三张图片。A、B 包含完整画面，忽略区域仅在差异图中以斜纹显示。");
        description.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(description, Dock.Top);
        body.Children.Add(description);
        var tabs = new TabControl();
        void AddTab(string title, BitmapSource image) => tabs.Items.Add(new TabItem { Header = title,
            Content = new Image { Source = image, Stretch = Stretch.Uniform, Margin = new Thickness(8) } });
        AddTab("修改前 A · before.png", package.Before);
        AddTab("修改后 B · after.png", package.After);
        AddTab("差异 · difference.png", package.Difference);
        body.Children.Add(tabs);
        packageReview = dialog;
        try
        {
            bool accepted = dialog.ShowDialog() == true;
            packageNotes = notes.Text;
            if (!accepted || closed || pairOperation?.IsCancellationRequested != false) return null;
        }
        finally { packageReview = null; }
        var picker = new SaveFileDialog { FileName = "SnapFusion-comparison.zip", DefaultExt = ".zip", AddExtension = true,
            Filter = "对比缺陷包 ZIP|*.zip", OverwritePrompt = true };
        return picker.ShowDialog(this) == true ? new(picker.FileName, packageNotes) : null;
    }
}
