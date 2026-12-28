using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App;

internal sealed partial class RecordingWindow
{
    private readonly Button trialButton;
    private readonly WrapPanel trialActions = new() { Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer playback = new();
    private readonly List<BitmapSource> trialFrames = [];
    private int playbackIndex;

    private void AddTrialControls(Panel parent)
    {
        var first = new Button { Content = "查看首帧" };
        var play = new Button { Content = "回放试录" };
        var clear = new Button { Content = "清除试录" };
        first.Click += (_, _) => { playback.Stop(); ShowTrialFrame(0); };
        play.Click += (_, _) =>
        {
            if (trialFrames.Count == 0 || suspended || closing) return;
            ShowTrialFrame(0);
            playback.Interval = TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerMillisecond * 40,
                current.DurationTicks / trialFrames.Count));
            playback.Start();
        };
        clear.Click += (_, _) =>
        {
            ResetTrial();
            current = new(true, RecordingState.Ready);
            Render();
        };
        playback.Tick += (_, _) =>
        {
            if (playbackIndex + 1 >= trialFrames.Count) playback.Stop();
            else ShowTrialFrame(playbackIndex + 1);
        };
        trialActions.Children.Add(first); trialActions.Children.Add(play); trialActions.Children.Add(clear);
        parent.Children.Add(trialActions);
    }

    private async Task ReceiveTrialAsync()
    {
        var packet = await client!.TakeTrialAsync();
        try
        {
            if (closing) return;
            var metadata = packet.Message;
            int stride = checked(metadata.SampleWidth * 4), frameSize = checked(stride * metadata.SampleHeight);
            var buffer = new byte[frameSize];
            try
            {
                for (int i = 0; i < metadata.SampleCount; i++)
                {
                    Buffer.BlockCopy(packet.Pixels, i * frameSize, buffer, 0, frameSize);
                    var frame = BitmapSource.Create(metadata.SampleWidth, metadata.SampleHeight, 96, 96,
                        PixelFormats.Bgra32, null, buffer, stride);
                    frame.Freeze(); trialFrames.Add(frame);
                }
            }
            finally { CryptographicOperations.ZeroMemory(buffer); }
            trialActions.Visibility = Visibility.Visible;
            preview.Height = Math.Min(248, Math.Max(128, ActualHeight * .36));
            _ = preview.Dispatcher.InvokeAsync(() => { if (trialFrames.Count > 0) preview.BringIntoView(); },
                DispatcherPriority.Loaded);
        }
        finally { CryptographicOperations.ZeroMemory(packet.Pixels); }
    }

    private void ShowTrialFrame(int frame)
    {
        if (frame < 0 || frame >= trialFrames.Count) return;
        playbackIndex = frame;
        preview.Visibility = Visibility.Visible;
        preview.Source = trialFrames[frame];
        status.Text = frame == 0 ? "试录首帧 · 请检查光标和背景，试录不会保存。" :
            $"试录回放 · 采样画面 {frame + 1} / {trialFrames.Count} · 仅在本机内存保留";
    }

    private void ResetTrial()
    {
        playback.Stop();
        if (trialFrames.Count > 0) preview.Source = null;
        trialFrames.Clear(); trialActions.Visibility = Visibility.Collapsed;
        preview.Height = 100;
    }
}
