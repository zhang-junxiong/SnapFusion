using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;

namespace SnapFusion.App;

public sealed partial class WorkbenchWindow
{
    // Only inactive tabs live here. The current editor stays on its existing export/history path.
    private sealed record Draft(int Order,BitmapSource Image,EditorView Editor,PixelPoint? Origin,CaptureDisplayLayout? Layout,
        Guid Session,string Kind,string? Source,string? File,long Revision,long Exported,long? Saved,bool UnsavedCapture)
    {
        internal bool NeedsSave=>Editor.HasPendingEdits || Saved!=Revision;
        internal long Pixels=>(long)Image.PixelWidth*Image.PixelHeight;
    }

    internal const int DocumentLimit=5;
    internal const long PixelLimit=40_000_000;
    private readonly List<Draft> inactiveDrafts=[];
    private readonly StackPanel documentTabs=new(){Orientation=Orientation.Horizontal};
    private readonly ScrollViewer tabStrip=new(){HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,
        Visibility=Visibility.Collapsed,Margin=new(0,0,0,6)};
    private readonly Button holdDraft=new(){Content=UiText.T("暂存草稿"),ToolTip="保留这一页和撤销记录，下一张图将在新标签中打开。仅保存在内存。",Visibility=Visibility.Collapsed};
    private int activeOrder,lastOrder;
    private long? savedAt;
    private string? currentFile;
    internal int DraftCount=>activeOrder==0?0:inactiveDrafts.Count+1;
    internal int ActiveDraft=>activeOrder;

    private FrameworkElement WithDrafts(UIElement canvas)
    {
        var panel=new DockPanel();
        tabStrip.Content=documentTabs;
        DockPanel.SetDock(tabStrip,Dock.Top);
        panel.Children.Add(tabStrip);panel.Children.Add(canvas);
        holdDraft.Click+=(_,_)=>EnableDrafts();
        Bind(Key.Tab,ModifierKeys.Control,()=>
        {
            int target=inactiveDrafts.Select(x=>x.Order).Order().FirstOrDefault(n=>n>activeOrder);
            if(inactiveDrafts.Count>0)SwitchDraft(target==0?inactiveDrafts.Min(x=>x.Order):target);
            return Task.CompletedTask;
        },()=>CurrentPage==WorkbenchPage.Home && inactiveDrafts.Count>0 && !DraftBusy);
        return panel;
    }

    private bool DraftBusy=>exiting || confirmingReplacement || IsOutputPending || IsImportPending || capturing;
    private Draft Snapshot()=>new(activeOrder,image!,editor!,imageOrigin,workbenchCaptureLayout,captureSessionId,sourceKind,
        sourceApplication,currentFile,editRevision,exportedRevision,savedAt,unsavedCapture);

    internal bool EnableDrafts()
    {
        if(DraftBusy || image is null || editor is null || activeOrder!=0 || !editor.TryCommitInteraction())return false;
        if((long)image.PixelWidth*image.PixelHeight>PixelLimit){status.Text="当前图片过大，请先保存。";return false;}
        activeOrder=lastOrder=1;
        RefreshTabs();
        status.Text=UiText.T("已暂存于内存。可打开、粘贴图片或将下一张截图送入高级编辑。Ctrl+Tab 切换。");
        return true;
    }

    private void CheckDraftCapacity(BitmapSource incoming)
    {
        if(activeOrder==0)return;
        if(DraftCount>=DocumentLimit || inactiveDrafts.Sum(d=>d.Pixels)+Snapshot().Pixels+
            (long)incoming.PixelWidth*incoming.PixelHeight>PixelLimit)
            throw new InvalidOperationException("已到 5 个标签或 4000 万像素的暂存上限，请先保存并关闭不再需要的草稿。");
        if(!editor!.TryCommitInteraction())throw new InvalidOperationException("请先完成当前编辑。");
    }

    internal bool SwitchDraft(int order)
    {
        if (DraftBusy || inactiveDrafts.FirstOrDefault(d=>d.Order==order) is not { } next || !editor!.TryCommitInteraction())return false;
        inactiveDrafts.Remove(next);
        inactiveDrafts.Add(Snapshot());
        RestoreDraft(next);
        return true;
    }

    private void RestoreDraft(Draft next)
    {
        editor!.Document.Changed-=OnEditorDocumentChanged;
        retainEditable.IsChecked=false;
        image=next.Image;editor=next.Editor;imageOrigin=next.Origin;workbenchCaptureLayout=next.Layout;
        activeOrder=next.Order;sourceKind=next.Kind;captureSessionId=next.Session;
        sourceApplication=settings.SourceAppEnabled && !settings.SensitiveMode?next.Source:null;
        editRevision=next.Revision;exportedRevision=next.Exported;unsavedCapture=next.UnsavedCapture;
        savedAt=next.Saved;currentFile=next.File;
        editor.Document.Changed+=OnEditorDocumentChanged;
        preview.Content=editor;
        hasLongImage=LocalRecognitionService.IsLong(image);
        InvalidateToolImages();refreshShell?.Invoke();UpdateOutputButtons();RefreshTabs();
        status.Text=string.Format(UiText.T("已切换到图片 {0}，标注和撤销记录已保留。"),activeOrder);
    }

    internal bool CloseDraft(int order,Func<bool> confirm)
    {
        if(DraftBusy || activeOrder==0)return false;
        if(inactiveDrafts.Count==0 && order==activeOrder)
        {
            activeOrder=0;RefreshTabs();status.Text=UiText.T("已结束多图暂存，当前图片保留。");return true;
        }
        var target=order==activeOrder?Snapshot():inactiveDrafts.FirstOrDefault(d=>d.Order==order);
        if(target is null)return false;
        if(target.NeedsSave && !ConfirmReplace(confirm,requireConfirmation:true))return false;
        if(order!=activeOrder)
        {
            inactiveDrafts.Remove(target);RefreshTabs();
        }
        else
        {
            var next=inactiveDrafts.MinBy(d=>Math.Abs(d.Order-order))!;
            inactiveDrafts.Remove(next);RestoreDraft(next);
        }
        return true;
    }

    private void ForgetSourceDetails()
    {
        if(settings.SensitiveMode) currentFile=null;
        sourceApplication=null;
        for(int i=0;i<inactiveDrafts.Count;i++)inactiveDrafts[i]=inactiveDrafts[i] with {Source=null,File=settings.SensitiveMode?null:inactiveDrafts[i].File};
        RefreshTabs();
    }

    private void UpdateDraftEntry()=>holdDraft.Visibility=CurrentPage==WorkbenchPage.Home && editor is not null && activeOrder==0?Visibility.Visible:Visibility.Collapsed;

    private void RefreshTabs()
    {
        UpdateDraftEntry();
        documentTabs.Children.Clear();
        tabStrip.Visibility=activeOrder==0?Visibility.Collapsed:Visibility.Visible;
        if(activeOrder==0)return;
        foreach(var d in inactiveDrafts.Append(Snapshot()).OrderBy(d=>d.Order))
        {
            bool selected=d.Order==activeOrder;
            string name=d.File is null || settings.SensitiveMode?UiText.T("图片")+" "+d.Order:Path.GetFileName(d.File);
            var label=new TextBlock{ Text=name+(d.NeedsSave?" *":""),TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=130 };
            var tab=new Button{Content=label,Margin=new(0,1,0,1),ToolTip=$"{name} · {d.Image.PixelWidth} × {d.Image.PixelHeight} · {UiText.T(d.NeedsSave?"未保存":"已保存")}"};
            if(selected)tab.SetResourceReference(StyleProperty,"PrimaryButton");
            System.Windows.Automation.AutomationProperties.SetName(tab,$"切换到图片 {d.Order}");
            tab.Click+=(_,_)=>SwitchDraft(d.Order);
            bool last=inactiveDrafts.Count==0;
            var remove=new Button { Content=last?UiText.T("结束暂存"):"×",MinWidth=26,Margin=new(1,1,6,1),
                ToolTip=last?UiText.T("返回单图模式，保留当前图片"):UiText.T("关闭此标签") };
            System.Windows.Automation.AutomationProperties.SetName(remove,last?UiText.T("结束暂存"):$"关闭图片 {d.Order}");
            remove.Click+=(_,_)=>CloseDraft(d.Order,()=>MessageBox.Show(this,$"图片 {d.Order} 尚未保存到文件。关闭会丢失此页编辑，确定继续？",
                "关闭草稿",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)==MessageBoxResult.OK);
            documentTabs.Children.Add(tab);documentTabs.Children.Add(remove);
            if(selected && IsVisible)tab.Loaded+=(_,_)=>tab.BringIntoView();
        }
    }
}
