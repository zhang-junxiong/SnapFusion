using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class UpdateViewTests
{
    [Fact]
    public void PlainReleaseNotesKeepLimitationsWithoutMarkdownPunctuation()
    {
        string result = UpdateView.PlainReleaseNotes("## 已知限制\n\n- **长图**请核对 `OCR`");
        Assert.Equal("已知限制" + Environment.NewLine + Environment.NewLine + "• 长图请核对 OCR", result);
    }

    [Fact]
    public Task VerifiedDownloadIsReusedWhenRestartIsDeferred() => G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "SnapFusion-update-ui", Guid.NewGuid().ToString("N"));
        byte[] bytes = [4, 2, 6, 1, 3];
        using var handler = new UpdateHandler(bytes); using var http = new HttpClient(handler);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        string? firstPath = null;
        async Task<string?> Install(string path, UpdatePackage package, CancellationToken cancellation)
        {
            Assert.Equal("1.1.0", package.Version);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path, cancellation));
            if (++attempts == 1)
            {
                firstPath = path;
                await release.Task.WaitAsync(cancellation);
                return "请先结束录制";
            }
            Assert.Equal(firstPath, path);
            return null;
        }
        UpdateView CreateView() => new(directory, "1.0.0", () => new GitHubUpdateClient(http), Install);
        var view = CreateView();
        var window = new Window { Content = view, Width = 900, Height = 650, ShowActivated = false };
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(0, handler.Count);
            var check = Descendants<Button>(view).Single(b => Equals(b.Content, "检查更新"));
            var update = Descendants<Button>(view).Single(b => Equals(b.Content, "更新并重启"));
            Assert.False(update.IsEnabled);
            Click(check); await WaitUntil(() => check.IsEnabled, token);
            Assert.Equal(1, handler.Count); Assert.True(update.IsEnabled);
            Click(update); await WaitUntil(() => firstPath is not null, token);
            Assert.False(update.IsEnabled); Click(update);
            Assert.Equal(1, attempts); Assert.Equal(2, handler.Count);
            release.SetResult(); await WaitUntil(() => update.IsEnabled, token);
            Assert.Contains(Descendants<TextBlock>(view), text => text.Text.Contains("先结束录制"));
            // Even a fresh view must reuse the verified bytes after the user finishes recording.
            view = CreateView(); window.Content = view; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            check = Descendants<Button>(view).Single(b => Equals(b.Content, "检查更新"));
            update = Descendants<Button>(view).Single(b => Equals(b.Content, "更新并重启"));
            Click(check); await WaitUntil(() => update.IsEnabled, token);
            Click(update); await WaitUntil(() => !File.Exists(firstPath), token);
            Assert.Equal(2, attempts); Assert.Equal(3, handler.Count);
            Assert.False(check.IsEnabled); Assert.False(update.IsEnabled);
        }
        finally { window.Close(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }, TestContext.Current.CancellationToken, null);

    [Fact]
    public Task InvalidDownloadCannotStartTheUpdaterAndAllowsRetry() => G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "SnapFusion-update-ui", Guid.NewGuid().ToString("N"));
        using var handler = new UpdateHandler([1, 2, 3]) { Corrupt = true }; using var http = new HttpClient(handler);
        int starts = 0;
        var view = new UpdateView(directory, "1.0.0", () => new GitHubUpdateClient(http),
            (_, _, _) => { starts++; return Task.FromResult<string?>(null); });
        var window = new Window { Content = view, ShowActivated = false };
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var check = Descendants<Button>(view).Single(b => Equals(b.Content, "检查更新"));
            var update = Descendants<Button>(view).Single(b => Equals(b.Content, "更新并重启"));
            Click(check); await WaitUntil(() => update.IsEnabled, token);
            Click(update); await WaitUntil(() => update.IsEnabled, token);
            Assert.Equal(0, starts);
            Assert.Contains(Descendants<TextBlock>(view), b => b.Text.Contains("校验失败"));
            handler.Corrupt = false; Click(update); await WaitUntil(() => starts == 1, token);
            Assert.Equal(3, handler.Count);
        }
        finally { window.Close(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }, TestContext.Current.CancellationToken, null);

    [Fact]
    public Task FailedHelperHandshakeKeepsTheWorkbenchRunning() => G02TestSupport.RunOnStaDispatcherAsync(async (_, _) =>
    {
        var window = new WorkbenchWindow(false);
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Assert.ThrowsAsync<IOException>(() => window.RestartForUpdateAsync(() => throw new IOException("Fixture")));
            Assert.True(window.IsVisible); Assert.True(window.IsEnabled); Assert.Null(window.UpdateBlocker());
            bool armed = false;
            Assert.Null(await window.RestartForUpdateAsync(() => { armed = true; return Task.CompletedTask; }));
            Assert.True(armed); Assert.False(window.IsVisible);
        }
        finally { if (window.IsVisible) window.Close(); }
    }, TestContext.Current.CancellationToken, null);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task WaitUntil(Func<bool> done, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (!done()) await Task.Delay(10, timeout.Token);
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i); if (child is T item) yield return item;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
    [Fact]
    public Task ProgressSurvivesNavigationAndUserCancelRemovesPartialDownload() =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            string folder = Path.Combine(Path.GetTempPath(),"SnapFusion-progress-" + Guid.NewGuid().ToString("N"));
            byte[] bytes = new byte[256 * 1024];
            using var handler = new UpdateHandler(bytes) { PauseAfterFirstBlock = true };
            using var client = new HttpClient(handler);
            var view = new UpdateView(folder,"1.0.0",()=>new GitHubUpdateClient(client),
                (_,_,_)=>throw new InvalidOperationException("A cancelled download must never reach installation."));
            var window = new Window { Content = view, Width=780,Height=530,ShowActivated=false };
            try
            {
                window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var check=Descendants<Button>(view).Single(b=>Equals(b.Content,"检查更新"));
                var download=Descendants<Button>(view).Single(b=>Equals(b.Content,"更新并重启"));
                var cancel=Descendants<Button>(view).Single(b=>Equals(b.Content,"取消"));
                var progress=Descendants<ProgressBar>(view).Single();
                Click(check); await WaitUntil(()=>download.IsEnabled,token);
                Click(download); await WaitUntil(()=>progress.Value>0 && progress.Value<1, token);
                string status=Descendants<TextBlock>(view).Single(t=>t.Text.Contains("25%")).Text;
                Assert.Contains("KiB",status); Assert.Contains("256",status);
                view.Visibility=Visibility.Collapsed;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                view.Visibility=Visibility.Visible;
                Assert.Equal(.25,progress.Value); Assert.Equal(2,handler.Count);
                Click(cancel); await WaitUntil(()=>download.IsEnabled,token);
                Assert.Empty(Directory.EnumerateFiles(folder,"*.partial",SearchOption.AllDirectories));
                Assert.Contains(Descendants<TextBlock>(view),t=>t.Text.Contains("已取消更新"));
                Assert.Equal(2,handler.Count);
            }
            finally { window.Close(); if(Directory.Exists(folder)) Directory.Delete(folder,true); }
        }, TestContext.Current.CancellationToken, null);

    private sealed class PausableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancellationToken=default)
        {
            if (Position > 0) await Task.Delay(Timeout.Infinite,cancellationToken);
            return await base.ReadAsync(buffer,cancellationToken);
        }
    }

    private sealed class UpdateHandler(byte[] bytes) : HttpMessageHandler
    {
        internal int Count;
        internal bool Corrupt, PauseAfterFirstBlock;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            HttpContent content = request.RequestUri!.Host == "api.github.com" ? new StringContent(JsonSerializer.Serialize(new[]
            {
                new { tag_name = "v1.1.0", draft = false, prerelease = false, body = "Owned update fixture", assets = new[]
                {
                    new { name = "SnapFusion-1.1.0-win-x64.zip", state = "uploaded", size = bytes.Length,
                        digest = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)),
                        browser_download_url = $"https://github.com/{GitHubUpdateClient.Repository}/releases/download/v1.1.0/SnapFusion-1.1.0-win-x64.zip" }
                } }
            })) : PauseAfterFirstBlock ? new StreamContent(new PausableStream(bytes)) : new ByteArrayContent(Corrupt ? new byte[bytes.Length] : bytes);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
