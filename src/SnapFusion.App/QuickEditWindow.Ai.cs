using System.Windows;
using System.Windows.Controls;
using SnapFusion.App.Services;

namespace SnapFusion.App;

public sealed partial class WorkbenchWindow
{
    private ScreenshotAiWorkspace? screenshotAi;
    private ScreenshotAiWorkspace GetScreenshotAi() =>
        screenshotAi ??= new ScreenshotAiWorkspace(dataDirectory, () => !settings.SensitiveMode && !applyingSettings && !exiting);

    private async Task ReviewWorkbenchAiAsync(ScreenshotAiTask task)
    {
        if (exiting || capturing || applyingSettings || IsOutputPending) return;
        if (settings.SensitiveMode) { status.Text = "敏感模式下仅可使用本地识别和对比。"; return; }
        var workspace = GetScreenshotAi();
        if (task == ScreenshotAiTask.Translate ? !workspace.CanTranslate : !workspace.Available) { OpenSettings(4); status.Text = "请先配置 OpenAI 截图助手。"; return; }
        long epoch = workspace.Epoch;
        ScreenshotAiPicture? picture = null;
        if (task != ScreenshotAiTask.Translate)
        {
            if (image is null) { status.Text = "请先在工作台截图或打开图片。"; return; }
            await OutputCurrentAsync(async (bitmap, _, token) =>
            {
                var current = editor;
                long revision = editRevision;
                var prepared = await ScreenshotAiPicture.PrepareForReviewAsync(this, bitmap, token);
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(editor, current) || revision != editRevision || editor?.HasPendingEdits == true)
                    return false;
                picture = prepared;
                return true;
            }, acknowledge: false, requireCurrent: true);
            if (picture is null) return;
        }
        if ((task == ScreenshotAiTask.Translate ? !workspace.CanTranslate : !workspace.Available) || workspace.Epoch != epoch || exiting || capturing) return;
        var review = new ScreenshotAiReviewWindow(workspace, task, picture,
            task == ScreenshotAiTask.Compare ? workspace.Before : null) { Owner = this };
        status.Text = "请在助手中核对内容。确认发送前不会联网。";
        review.ShowDialog();
        if (!exiting) status.Text = "已关闭截图助手，工作台图片已保留。";
    }
}

public sealed partial class QuickEditWindow
{
    private bool preparingAi;
    private bool HasAiRecognitionActions() => services.AiWorkspace?.Invoke().CanTranslate == true;

    private void AddAiRecognitionActions(ItemCollection items, Func<string> selectedText)
    {
        var workspace=services.AiWorkspace?.Invoke();
        if(workspace?.CanTranslate!=true)return;
        void Add(string name, Action action, bool enabled=true)
        {
            var item=new MenuItem{Header=name,IsEnabled=enabled};item.Click+=(_,_)=>action();items.Add(item);
        }
        foreach(var kind in new[]{ScreenshotAiTask.DefectDraft,ScreenshotAiTask.Compare,ScreenshotAiTask.Translate,ScreenshotAiTask.Table})
        {
            if (kind != ScreenshotAiTask.Translate && !workspace.Available) continue;
            var action=kind;
            Add(ScreenshotAiReviewWindow.TitleFor(action)+"…",()=>_=OpenScreenshotAiAsync(workspace,action,selectedText()),
                action!=ScreenshotAiTask.Translate || !string.IsNullOrWhiteSpace(selectedText()));
        }
        if (!workspace.Available) return;
        items.Add(new Separator());
        Add("将当前选区记为对比前图（仅本机本次运行）",()=>_=OpenScreenshotAiAsync(workspace,null,""));
        if(workspace.Before is not null)Add("清除已记住的对比前图",()=>{workspace.ClearBefore();ShowNotice("已清除对比前图。");});
    }

    private async Task OpenScreenshotAiAsync(ScreenshotAiWorkspace workspace,ScreenshotAiTask? kind,string selected)
    {
        bool Allowed() => kind == ScreenshotAiTask.Translate ? workspace.CanTranslate : workspace.Available;
        if(preparingAi || finished || IsOutputPending || !recognitionOpen || !Allowed())return;
        long epoch=workspace.Epoch;
        var capturedSession=session; var capturedPanel=readPanel; var batch=readItems;
        int revision=capturedSession.Revision;
        bool Valid()=>!finished && recognitionOpen && ReferenceEquals(readPanel,capturedPanel) && ReferenceEquals(readItems,batch) && ReferenceEquals(capturedSession,session) && session.Revision==revision && Allowed() && workspace.Epoch==epoch;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        void OnClosed(object? sender,EventArgs e)=>cts.Cancel();
        void Revoke()=>cts.Cancel();
        preparingAi=true; Closed+=OnClosed;workspace.Revoked+=Revoke;
        try
        {
            ScreenshotAiPicture? image=null;
            if(kind!=ScreenshotAiTask.Translate)
            {
                ShowNotice("正在准备当前选区，尚未发送。");
                // Same compositor as Save/Copy: only the approved crop and edits, never session.Source or its OCR.
                var composed=await rendering.ExportAsync(capturedSession.Document,cts.Token);
                if(!Valid())return;
                bool suppress=suppressDeactivate; suppressDeactivate=true;
                try { image=await ScreenshotAiPicture.PrepareForReviewAsync(this,composed,cts.Token); }
                finally { suppressDeactivate=suppress; }
            }
            if(!Valid())return;
            if(kind is null)
            {
                if(workspace.Remember(image!,epoch))ShowNotice("已记为本次运行的对比前图，未发送。");
                return;
            }
            var review=new ScreenshotAiReviewWindow(workspace,kind.Value,image,kind==ScreenshotAiTask.Compare?workspace.Before:null,selected);
            var translationRuns = readRuns;
            if (kind == ScreenshotAiTask.Translate && translationRuns.Length > 0 &&
                translationRuns.All(r => r.Bounds.HasValue) &&
                selected == string.Join(Environment.NewLine, translationRuns.Select(r => r.Text)))
                review.EnableOverlay(selected, translationRuns.Length);
            bool was=suppressDeactivate;suppressDeactivate=true;
            try{review.Owner=this;review.ShowDialog();}
            finally{suppressDeactivate=was;}
            if (Valid() && ReferenceEquals(translationRuns, readRuns) && review.OverlayLines is { } lines)
                ShowTranslatedLines(workspace, lines);
        }
        catch(OperationCanceledException){ }
        catch(Exception error) when(error is not OutOfMemoryException){if(!finished)ShowNotice("无法准备 AI 输入。请缩小选区或重新选择文字，原截图已保留。");}
        finally{preparingAi=false;Closed-=OnClosed;workspace.Revoked-=Revoke;}
    }
}
