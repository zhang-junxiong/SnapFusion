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
    public Task OnlyExplicitClicksCheckAndDownloadTheVerifiedPackage() => G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "SnapFusion-update-ui", Guid.NewGuid().ToString("N"));
        byte[] bytes = [4, 2, 6, 1, 3];
        using var handler = new UpdateHandler(bytes); using var http = new HttpClient(handler);
        var view = new UpdateView(directory, "1.0.0", () => new GitHubUpdateClient(http));
        var window = new Window { Content = view, Width = 900, Height = 650, ShowActivated = false };
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(0, handler.Count);
            var buttons = Descendants<Button>(view).ToArray();
            Button Find(string caption) => buttons.Single(b => Equals(b.Content, caption));
            Assert.False(Find("下载更新包").IsEnabled); Assert.False(Find("打开下载位置").IsEnabled);
            Find("检查更新").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntil(() => Find("检查更新").IsEnabled, token);
            Assert.Equal(1, handler.Count); Assert.True(Find("下载更新包").IsEnabled);
            Find("下载更新包").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntil(() => Find("检查更新").IsEnabled, token);
            Assert.Equal(2, handler.Count); Assert.True(Find("打开下载位置").IsEnabled);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(view.DownloadedPath!, token));
            Assert.Contains(Descendants<TextBlock>(view), text => text.Text.Contains("校验通过"));
        }
        finally { window.Close(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }, TestContext.Current.CancellationToken, null);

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
    private sealed class UpdateHandler(byte[] bytes) : HttpMessageHandler
    {
        internal int Count;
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
            })) : new ByteArrayContent(bytes);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
