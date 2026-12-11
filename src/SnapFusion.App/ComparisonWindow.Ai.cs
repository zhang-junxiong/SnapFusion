using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;

namespace SnapFusion.App;

internal sealed partial class ComparisonWindow
{
    private Button? aiCompare;
    private ScreenshotAiWorkspace? aiWorkspace;
    private ScreenshotAiReviewWindow? aiReview;
    private int aiGate;

    private void AddAiCompare(Panel buttons,ScreenshotAiWorkspace? workspace)
    {
        aiWorkspace=workspace;if(workspace is null)return;
        aiCompare=Button(buttons,"AI 对比 A / B…",OpenAiCompareAsync,refresh:false);
        Loaded+=(_,_)=>RefreshAiAvailability();
        Activated+=(_,_)=>RefreshAiAvailability();
        workspace.Revoked+=RevokeAi;
        Closed+=(_,_)=>{workspace.Revoked-=RevokeAi;SuspendComparisonAi();};
        RefreshAiAvailability();
    }
    private void RevokeAi(){SuspendComparisonAi();if(aiCompare is not null)aiCompare.Visibility=Visibility.Collapsed;}
    private void SuspendComparisonAi(){aiGate++;if(aiReview?.IsVisible==true)aiReview.Close();}
    internal void RefreshAiAvailability()
    {
        if(aiCompare is null)return;
        aiCompare.Visibility=aiWorkspace?.Available==true?Visibility.Visible:Visibility.Collapsed;
        aiCompare.IsEnabled=!closed&&!busyCommand&&a is not null&&b is not null;
    }
    private async Task OpenAiCompareAsync()
    {
        if(aiWorkspace is not {} ws || !ws.Available || a is not {} first || b is not {} second)return;
        int gate=aiGate;long epoch=ws.Epoch;
        var token=lifetime.Token;
        // These are the two decoded user-selected inputs, not the difference preview or paths.
        static BitmapSource Visible(Input src)
        {
            var img=BitmapSource.Create(src.Width,src.Height,96,96,PixelFormats.Bgra32,null,src.Pixels,checked(src.Width*4));
            img.Freeze();return img;
        }
        var left=await ScreenshotAiPicture.PrepareAsync(Visible(first),token);
        if(closed||gate!=aiGate)return;
        var right=await ScreenshotAiPicture.PrepareAsync(Visible(second),token);
        if(closed||gate!=aiGate||ws.Epoch!=epoch||!ws.Available||!ReferenceEquals(a,first)||!ReferenceEquals(b,second))return;
        aiReview=new(ws,ScreenshotAiTask.Compare,right,left){Owner=this};
        try{aiReview.ShowDialog();}finally{aiReview=null;}
    }
}