using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SnapFusion.App.Services;

namespace SnapFusion.App;

internal sealed class BugAttachmentWindow:Window
{
    private const string OutdatedMessage = "工作台图像已更改。请刷新为最新编辑图像，核对预览后再导出。";
    private BitmapSource? image;
    private readonly Image preview = new() { Stretch = Stretch.Uniform, Height = 200 };
    private readonly Func<Action<BitmapSource>, CancellationToken, Task>? refreshSource;
    private readonly Button refresh = new() { Content = "刷新为最新编辑图像", HorizontalAlignment = HorizontalAlignment.Left };
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? export;
    private readonly TextBox notes=new(){AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Height=130,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxLength=BugAttachmentExport.MaximumNoteCharacters};
    private readonly CheckBox environment=new(){Content="加入下列环境信息",IsChecked=false,Margin=new(0,12,0,4)};
    private readonly TextBlock environmentPreview=new(){TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock manifest=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,12,0,8)};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,8)};
    private readonly Button save=new(){Content="导出上述附件…",MinHeight=38,Padding=new(12,6,12,6),Margin=new(0,0,8,0)};
    private readonly Button cancel=new(){Content="取消导出",MinHeight=38,Padding=new(12,6,12,6),IsEnabled=false};
    private bool busy,closing,canClose;
    internal Task PendingOperation{get;private set;}=Task.CompletedTask;
    internal Task CleanupTask{get;private set;}=Task.CompletedTask;
    internal WindowWorkArea WorkAreaSizing { get; }
    internal BugAttachmentPlan CurrentPlan=>BugAttachmentExport.Plan(image ?? throw new InvalidOperationException(OutdatedMessage),notes.Text,environment.IsChecked==true);
    public BugAttachmentWindow(BitmapSource source, Func<Action<BitmapSource>, CancellationToken, Task>? refreshSource = null,
        string initialNotes = "")
    {
        environmentPreview.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush");
        image=BugAttachmentExport.Plan(source,initialNotes,false).Image;
        notes.Text = initialNotes;
        this.refreshSource = refreshSource;
        preview.Source = image;
        Title="SnapFusion · 问题附件";Width=680;Height=820;MinWidth=500;MinHeight=550;
        var root=new DockPanel{Margin=new(20)};
        var footer=new StackPanel{Margin=new(0,12,0,0)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var body=new StackPanel();root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});Content=root;
        body.Children.Add(UiLayout.PageTitle("导出问题附件"));
        UiTheme.SetButtonIcon(save, "export");
        body.Children.Add(new TextBlock{Text="确认截图与备注后导出 ZIP。",TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,8)});
        body.Children.Add(UiLayout.Card(preview,new Thickness(8)));
        refresh.Visibility = refreshSource is null ? Visibility.Collapsed : Visibility.Visible;
        refresh.Click += async (_, _) => await RefreshAsync();
        body.Children.Add(refresh);
        body.Children.Add(new Label{Content="问题说明 / 复现步骤（最多 10,000 字符）",Target=notes});body.Children.Add(notes);
        AutomationProperties.SetName(notes,"问题备注");body.Children.Add(environment);body.Children.Add(environmentPreview);body.Children.Add(manifest);
        var buttons=new WrapPanel();buttons.Children.Add(save);buttons.Children.Add(cancel);footer.Children.Add(buttons);footer.Children.Add(status);save.Style=UiTheme.Style("PrimaryButton");
        environment.Checked+=(_,_)=>UpdateManifest();environment.Unchecked+=(_,_)=>UpdateManifest();
        save.Click+=(_,_)=>SaveAsync();cancel.Click+=(_,_)=>export?.Cancel();
        Closing+=OnClosing;UpdateManifest();
        WorkAreaSizing=new WindowWorkArea(this,_=>status.Text="显示器工作区暂不可用，请手动调整窗口；附件内容已保留。");
    }
    private void UpdateManifest()
    {
        if (image is null)
        {
            manifest.Text = OutdatedMessage;
            return;
        }
        var selected=CurrentPlan.Environment;
        environmentPreview.Text=selected is null?"可选：应用版本、Windows 版本、进程架构。":$"应用 {selected.AppVersion} · Windows {selected.OsVersion} · {selected.Architecture}";
        manifest.Text=$"导出清单：\nscreenshot.png（{image.PixelWidth} × {image.PixelHeight}）\nnotes.txt（此处填写的备注）\nmanifest.json（文件尺寸与校验值）"+(selected is null?"":"\nenvironment.json（仅上方三项）");
    }
    internal void InvalidateSource()
    {
        if (closing) return;
        export?.Cancel();
        image = null;
        preview.Source = null;
        save.IsEnabled = false;
        status.Text = OutdatedMessage;
        UpdateManifest();
    }

    internal Task RefreshAsync()
    {
        if (refreshSource is null || closing || busy) return Task.CompletedTask;
        return RegisteredUiOperation.Start(task => PendingOperation = task, async () =>
        {
            busy = true;
            refresh.IsEnabled = save.IsEnabled = false;
            try
            {
                await refreshSource(bitmap =>
                {
                    lifetime.Token.ThrowIfCancellationRequested();
                    image = BugAttachmentExport.Plan(bitmap, notes.Text, environment.IsChecked == true).Image;
                    preview.Source = image;
                    UpdateManifest();
                    status.Text = "已刷新为最新编辑图像，请核对截图后导出。";
                }, lifetime.Token);
            }
            catch (OperationCanceledException) { if (!closing) status.Text = "已取消刷新。"; }
            catch (ArgumentException) { status.Text = "最新图片超过附件上限，请先裁剪后刷新。"; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { status.Text = "未取得最新编辑图像，请完成编辑后刷新重试。"; }
            finally
            {
                busy = false;
                if (!closing) { refresh.IsEnabled = true; save.IsEnabled = image is not null; }
            }
        });
    }
    private Task SaveAsync()=>SaveToAsync(()=>
    {
        var dialog=new SaveFileDialog{FileName="SnapFusion-issue.zip",Filter="问题附件 ZIP|*.zip",DefaultExt=".zip",AddExtension=true,OverwritePrompt=true};
        return dialog.ShowDialog(this)==true?dialog.FileName:null;
    });
    internal Task SaveToAsync(Func<string?> chooseFile,Func<BugAttachmentPlan,string,CancellationToken,Task>? saveArchive=null)
    {
        ArgumentNullException.ThrowIfNull(chooseFile);
        if(busy||closing||image is null)return Task.CompletedTask;
        return RegisteredUiOperation.Start(task=>PendingOperation=task,()=>SaveArchiveAsync(chooseFile,saveArchive));
    }
    private async Task SaveArchiveAsync(Func<string?> chooseFile,Func<BugAttachmentPlan,string,CancellationToken,Task>? saveArchive)
    {
        busy=true;save.IsEnabled=notes.IsEnabled=environment.IsEnabled=false;cancel.IsEnabled=true;export=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        refresh.IsEnabled = false;
        try
        {
            var plan=CurrentPlan;string? path=chooseFile();export.Token.ThrowIfCancellationRequested();
            if(path is null){status.Text="已取消导出，附件内容保留。";return;}
            status.Text="正在导出清单中的文件…";
            var destination = Path.GetFullPath(path);
            if (saveArchive is null) await BugAttachmentExport.SaveAsync(plan, destination, export.Token, Dispatcher);
            else await saveArchive(plan, destination, export.Token);
            if(!closing && image is not null)status.Text="附件已保存到所选位置。";
        }
        catch(OperationCanceledException){if(!closing)status.Text=image is null ? OutdatedMessage : "已取消导出，附件内容保留。";}
        catch(Exception ex)when(ex is not OutOfMemoryException){if(!closing)status.Text="附件未能保存，请检查目标位置、文件占用、只读属性或存储空间；附件内容保留，可重试。";}
        finally{export.Dispose();export=null;busy=false;cancel.IsEnabled=false;if(!closing){refresh.IsEnabled=notes.IsEnabled=environment.IsEnabled=true;save.IsEnabled=image is not null;}}
    }
    private void OnClosing(object? sender,CancelEventArgs e)
    {
        if(canClose)return;e.Cancel=true;if(closing)return;closing=true;lifetime.Cancel();CleanupTask=CloseAsync();
    }
    private async Task CloseAsync()
    {
        // Leave the current Closing event before attempting the final close, even when idle.
        await System.Windows.Threading.Dispatcher.Yield();
        await PendingOperation;lifetime.Dispose();canClose=true;Close();
    }
}
