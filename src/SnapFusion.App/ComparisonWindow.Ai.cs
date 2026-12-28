using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Compare;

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
        var regions = ignoredRegions.ToArray();
        int dx = 0, dy = 0;
        string? notice = null;
        if (regions.Length > 0)
        {
            var layout = ImageRegistration.Resolve(first.Width, first.Height, second.Width, second.Height, Options());
            var answer = MessageBox.Show(this, $"有 {regions.Length} 个忽略区域。忽略只影响本地差异计算，原图中的内容仍然可见。\n是否将两张图中的对应区域涂黑后再预览？\n选择“否”将预览未遮挡的原图。此步骤不会发送图片。",
                "对比前核对遮挡范围", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (answer == MessageBoxResult.Cancel || closed || gate != aiGate) return;
            dx = layout.OffsetX; dy = layout.OffsetY;
            if (answer == MessageBoxResult.No) regions = [];
            notice = regions.Length == 0 ? "已选择不遮挡。忽略区域仍在图中，请核对两张图片。" :
                $"已按 B 偏移 ({dx}, {dy}) 在原始 A、B 副本上涂黑相交区域。另选前图不会自动遮挡。";
        }
        var left=await ScreenshotAiPicture.PrepareForReviewAsync(this, MaskedCopy(first.Width,first.Height,first.Pixels,regions,0,0),token);
        if(closed||gate!=aiGate)return;
        var right=await ScreenshotAiPicture.PrepareForReviewAsync(this, MaskedCopy(second.Width,second.Height,second.Pixels,regions,dx,dy),token);
        if(closed||gate!=aiGate||ws.Epoch!=epoch||!ws.Available||!ReferenceEquals(a,first)||!ReferenceEquals(b,second))return;
        aiReview=new(ws,ScreenshotAiTask.Compare,right,left,comparisonNotice:notice){Owner=this};
        try{aiReview.ShowDialog();}finally{aiReview=null;}
    }

    internal static BitmapSource MaskedCopy(int width, int height, byte[] source,
        IReadOnlyList<ComparisonRegion> regions, int dx, int dy)
    {
        // Coordinates are relative to A, even when the combined canvas starts at a negative offset.
        var pixels = regions.Count == 0 ? source : (byte[])source.Clone();
        try
        {
            foreach (var r in regions)
            {
                int x0 = Math.Clamp(r.X - dx, 0, width), x1 = Math.Clamp(r.X + r.Width - dx, 0, width);
                int y0 = Math.Clamp(r.Y - dy, 0, height), y1 = Math.Clamp(r.Y + r.Height - dy, 0, height);
                for (int y = y0; y < y1; y++)
                {
                    var row = pixels.AsSpan((y * width + x0) * 4, (x1 - x0) * 4);
                    row.Clear();
                    for (int a = 3; a < row.Length; a += 4) row[a] = 255;
                }
            }
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, checked(width * 4));
            image.Freeze();
            return image;
        }
        finally { if (!ReferenceEquals(source, pixels)) System.Security.Cryptography.CryptographicOperations.ZeroMemory(pixels); }
    }
}
