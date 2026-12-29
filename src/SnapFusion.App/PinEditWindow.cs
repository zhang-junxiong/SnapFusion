using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using SnapFusion.Editor;

namespace SnapFusion.App;

/// <summary>Independent draft. The caller commits the flattened result to exactly one pin.</summary>
internal sealed class PinEditWindow : Window
{
    private readonly Func<BitmapSource, bool, Task<string?>> commit;
    private readonly EditorView editor;
    private readonly TextBlock status;
    private readonly Button apply, create, cancel;
    private readonly CancellationTokenSource lifetime = new();
    private bool closed, committing, accepted;
    internal Task Pending { get; private set; } = Task.CompletedTask;

    internal PinEditWindow(BitmapSource source, Func<BitmapSource, bool, Task<string?>> commit)
    {
        this.commit = commit;
        Title = "SnapFusion · 编辑贴图";
        Width = Math.Min(1000, SystemParameters.WorkArea.Width);
        Height = Math.Min(720, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(560, Width);
        MinHeight = Math.Min(360, Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        var panel = new DockPanel { Margin = new(12) };
        var bottom = new StackPanel { Margin = new(0,8,0,0) };
        status = UiLayout.Caption("只更新当前贴图。历史记录、已导出的文件和其他贴图仍是独立副本。");
        bottom.Children.Add(status);
        var commands = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0,8,0,0) };
        bottom.Children.Add(commands);
        cancel = new Button { Content = "取消", Margin = new(4) };
        create = new Button { Content = "另贴一张", Margin = new(4) };
        apply = new Button { Content = "更新原贴图", Margin = new(4), ToolTip = "更新原贴图（Ctrl+T）" };
        apply.SetResourceReference(StyleProperty, "PrimaryButton");
        commands.Children.Add(cancel); commands.Children.Add(create); commands.Children.Add(apply);
        DockPanel.SetDock(bottom, Dock.Bottom); panel.Children.Add(bottom);
        panel.Children.Add(editor = new EditorView(source));
        Content = panel;
        cancel.Click += (_, _) => { accepted = true; Close(); };
        create.Click += (_, _) => StartCommit(true);
        apply.Click += (_, _) => StartCommit(false);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.T && Keyboard.Modifiers == ModifierKeys.Control)
            { e.Handled = true; StartCommit(false); }
        };
        Closing += (_, e) =>
        {
            if (committing) { e.Cancel = true; return; }
            if (!accepted && editor.HasEdits && MessageBox.Show(this, "放弃本次贴图编辑？", Title,
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) e.Cancel = true;
        };
        Closed += (_, _) => { closed = true; lifetime.Cancel(); lifetime.Dispose(); };
    }

    private void StartCommit(bool another)
    {
        if (!committing && !closed) Pending = CommitAsync(another);
    }

    private async Task CommitAsync(bool another)
    {
        committing = true;
        try
        {
            // Commit the current text field before disabling the editor.
            var export = editor.ExportAsync(lifetime.Token);
            editor.IsEnabled = apply.IsEnabled = create.IsEnabled = cancel.IsEnabled = false;
            status.Text = "正在合成贴图…";
            var image = await export;
            if (closed) return;
            string? warning = await commit(image, another);
            if (closed) return;
            accepted = true;
            if (warning is not null) MessageBox.Show(this, warning, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!closed) status.Text = error is InvalidOperationException ? error.Message : "未能提交贴图，编辑内容仍保留。";
        }
        finally
        {
            committing = false;
            if (!closed)
            {
                if (accepted) Close();
                else editor.IsEnabled = apply.IsEnabled = create.IsEnabled = cancel.IsEnabled = true;
            }
        }
    }
}
