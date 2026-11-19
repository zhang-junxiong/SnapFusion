using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SnapFusion.App.Services;

namespace SnapFusion.App;

internal sealed class DiscardSessionDialog : Window
{
    internal WindowWorkArea WorkAreaSizing { get; }
    internal Button KeepButton { get; } = new() { Content = "继续使用", IsDefault = true, IsCancel = true };
    internal Button DiscardButton { get; } = new() { Content = "放弃本次保存并退出" };

    internal DiscardSessionDialog()
    {
        Title = "放弃本次保存并退出？"; Width = 540; Height = 310; MinWidth = 360; MinHeight = 250;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock { Text = "当前内容尚未全部保存", FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock
        {
            Text = "退出后，尚未另存的图片、标注和贴图变化将丢失。请先取消并保存需要保留的内容。\n\n本次不再保存贴图快照。此前已保存的文件和历史不会删除；上次成功保存的快照保留，下次启动可能恢复旧贴图或旧布局。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 16)
        });
        var buttons = new WrapPanel(); buttons.Children.Add(KeepButton); buttons.Children.Add(DiscardButton); content.Children.Add(buttons);
        KeepButton.Style = UiTheme.Style("PrimaryButton"); DiscardButton.Style = UiTheme.Style("DangerButton");
        Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        KeepButton.Click += (_, _) => DialogResult = false;
        DiscardButton.Click += (_, _) => DialogResult = true;
        PreviewKeyDown += (_, args) => { if (args.Key == Key.Escape) { args.Handled = true; DialogResult = false; } };
        Loaded += (_, _) => KeepButton.Focus();
        WorkAreaSizing = new WindowWorkArea(this, _ => Title = "放弃本次保存并退出？（可手动调整窗口）");
    }
}
