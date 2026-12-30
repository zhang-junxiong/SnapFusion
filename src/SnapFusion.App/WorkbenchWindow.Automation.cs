using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SnapFusion.App.Automation;

namespace SnapFusion.App;

public sealed partial class WorkbenchWindow
{
    private CaptureChannel? desktopChannel;
    private bool desktopChannelEnabled;

    internal void StartAutomation()
    {
        desktopChannelEnabled=true;
        ReloadAutomation();
    }

    private void ReloadAutomation()
    {
        desktopChannel?.Dispose();
        desktopChannel=null;
        if(!desktopChannelEnabled || exiting || settings.SensitiveMode || settingsStore.IsReadOnly)return;
        try
        {
            var policy=new AutomationPermissions(dataDirectory);
            if(!policy.Load().Any(g=>g.Capture))return;
            policy.CheckEnabled();
            var broker=new DesktopApproval(policy,()=>!exiting && !applyingSettings && !capturing &&
                !settings.SensitiveMode && activeQuickEdit is null && !IsOutputPending);
            desktopChannel=new CaptureChannel(policy,(request,grant,token)=>
                Dispatcher.InvokeAsync(()=>broker.RequestAsync(request,grant,token)).Task.Unwrap());
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        {status.Text="外部截图服务未启用，请检查本地授权与配置。";}
    }

    private Task OpenAutomationAsync()
    {
        if (!persistenceEnabled)return Task.CompletedTask;
        var policy=new AutomationPermissions(dataDirectory);
        var window=new Window { Title=UiText.T("SnapFusion · 本地自动化"),Owner=this,Width=700,Height=625,
            MinWidth=445,MinHeight=365,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false };
        var body=new StackPanel{Margin=new(20)};
        window.Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        body.Children.Add(UiLayout.PageTitle(UiText.T("本地自动化")));
        body.Children.Add(UiLayout.Caption(UiText.T("默认关闭。选定的调用程序可以读取目录内的图片、识别文字、对比或创建新文件，结果将返回给它。请使用专门的本地文件夹。脚本解释器的授权适用于通过它启动的所有脚本。")));
        var path=UiLayout.Text(Path.Combine(AppContext.BaseDirectory,"SnapFusion.Cli.exe"),13);
        path.Margin=new(0,8,0,6);body.Children.Add(path);
        var list=new ListBox { MinHeight=74,MaxHeight=156,Margin=new(0,6,0,6) };
        body.Children.Add(list);
        var detail=UiLayout.Caption("");body.Children.Add(detail);
        var buttons=new WrapPanel();body.Children.Add(buttons);
        var note=UiLayout.Text("",13);
        var mcp=new CheckBox{ Content=UiText.T("允许此程序通过 MCP 标准输入输出调用"),Margin=new(0,10,0,6) };
        var capture=new CheckBox{ Content=UiText.T("允许请求桌面截图（每次预览后确认）"),Margin=new(0,0,0,6) };
        var choices=new StackPanel();body.Children.Add(choices);
        var add=new Button{Content=UiText.T("选择调用程序和工作目录…"),HorizontalAlignment=HorizontalAlignment.Left};
        choices.Children.Add(mcp);choices.Children.Add(capture);choices.Children.Add(add);
        body.Children.Add(UiLayout.Caption(UiText.T("选择直接启动 CLI 的应用程序。可执行文件内容改变后必须重新授权。敏感模式会暂停外部请求。撤销不会删除已保存的文件。")));
        note.Margin=new(0,8,0,8);body.Children.Add(note);
        var close=new Button{Content=UiText.T("关闭"),IsCancel=true,HorizontalAlignment=HorizontalAlignment.Right};body.Children.Add(close);
        var remove=new Button{Content=UiText.T("撤销所选"),Margin=new(0,6,8,0)};
        var reset=new Button{Content=UiText.T("全部撤销"),Margin=new(0,6,8,0)};
        buttons.Children.Add(remove);buttons.Children.Add(reset);
        bool busy=false;
        window.Closing+=(_,e)=>{ if(busy && !exiting)e.Cancel=true; };
        void Refresh()
        {
            try
            {
                var approved=policy.Load();
                list.ItemsSource=approved;list.SelectedIndex=approved.Length>0?0:-1;
                note.Text=settings.SensitiveMode?UiText.T("敏感模式已开启，自动化已暂停。"):approved.Length==0?UiText.T("尚未授权任何应用。"):$"已授权 {approved.Length} 个应用。";
                add.IsEnabled=!settings.SensitiveMode && !settingsStore.IsReadOnly;
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            { add.IsEnabled=false;note.Text="无法读取旧授权。可通过全部撤销后重新添加。"; }
        }
        list.SelectionChanged+=(_,_)=>{
            var row=list.SelectedItem as AutomationGrant;
            detail.Text=row is null?"":row.Application+"\nSHA-256  "+row.Sha256;
            remove.IsEnabled=row is not null;
        };
        async void Apply(Func<Task<AutomationGrant[]?>> edit)
        {
            if(busy)return;
            busy=true;body.IsEnabled=false;
            try
            {
                var next=await edit();
                if(next is null || exiting || !window.IsVisible)return;
                if(next.Length>0 && !File.Exists(Path.Combine(dataDirectory,"config.json")) && !settingsStore.IsReadOnly)settingsStore.Save(settings);
                policy.Store(next);ReloadAutomation();Refresh();
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            { note.Text="无法保存授权。请选择本机程序和专用目录，避开链接及系统目录。最多授权 16 个应用。"; }
            finally {busy=false;body.IsEnabled=true;}
        }
        remove.Click+=(_,_)=>Apply(()=>Task.FromResult<AutomationGrant[]?>(policy.Load().Where(g=>g!=list.SelectedItem as AutomationGrant).ToArray()));
        reset.Click+=(_,_)=>Apply(()=>Task.FromResult<AutomationGrant[]?>([]));
        add.Click+=(_,_)=>Apply(async ()=>
        {
            var app=new OpenFileDialog{Title="选择实际调用 SnapFusion.Cli 的程序",Filter="应用程序|*.exe"};
            if(app.ShowDialog(window)!=true)return null;
            var folder=new OpenFolderDialog{Title="选择独立的本机图片文件夹"};
            if(folder.ShowDialog(window)!=true)return null;
            var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.FolderName));
            AutomationPermissions.ValidateLocal(root);
            foreach(var restricted in new[]{dataDirectory,AppContext.BaseDirectory,Environment.SystemDirectory,Environment.GetFolderPath(Environment.SpecialFolder.Windows)})
                if((root+"\\").StartsWith(Path.TrimEndingDirectorySeparator(restricted)+"\\",StringComparison.OrdinalIgnoreCase))
                    throw new AutomationFault("INVALID_DIRECTORY");
            string hash=await AutomationPermissions.DigestAsync(app.FileName,lifetime.Token);
            bool allowCapture=capture.IsChecked==true,allowMcp=mcp.IsChecked==true;
            string message=$"应用程序\n{app.FileName}\n\n工作目录\n{root}\n\n允许 CLI{(allowMcp?" 与 MCP":"")} 读取图片和写入新文件。{(allowCapture?"允许请求交互式截图。":"不允许请求截图。")}\n该程序可自行处理或发送返回的内容。";
            if(settings.SensitiveMode || exiting || MessageBox.Show(window,message,"确认授予访问权限",MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return null;
            var grant=new AutomationGrant(Guid.NewGuid(),app.FileName,hash,root,allowMcp,allowCapture);
            return [..policy.Load().Where(g=>!g.Application.Equals(app.FileName,StringComparison.OrdinalIgnoreCase)),grant];
        });
        Refresh(); window.ShowDialog();
        return Task.CompletedTask;
    }
}
