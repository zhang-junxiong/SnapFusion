using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using SnapFusion.Infrastructure;

namespace SnapFusion.App;

public sealed class UpdateView : UserControl
{
    private readonly Button check = new() { Content = "检查更新" };
    private readonly Button download = new() { Content = "下载更新包", IsEnabled = false };
    private readonly Button open = new() { Content = "打开下载位置", IsEnabled = false };
    private readonly Button cancel = new() { Content = "取消", Visibility = Visibility.Collapsed };
    private readonly TextBlock status = new() { Text = "尚未检查更新。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 12) };
    private readonly TextBlock notes = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar progress = new() { Height = 5, Minimum = 0, Maximum = 1, Visibility = Visibility.Collapsed };
    private readonly CheckBox previews = new() { Content = "包含预览版本", Margin = new Thickness(0, 14, 0, 18) };
    private readonly string directory;
    private readonly Func<GitHubUpdateClient> createClient;
    private readonly string currentVersion;
    private UpdatePackage? package;
    private CancellationTokenSource? operation;
    internal string? DownloadedPath { get; private set; }

    public UpdateView(string dataDirectory) : this(dataDirectory,
        typeof(UpdateView).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0",
        () => new GitHubUpdateClient()) { }

    internal UpdateView(string dataDirectory, string currentVersion, Func<GitHubUpdateClient> createClient)
    {
        this.createClient = createClient; this.currentVersion = currentVersion;
        directory = Path.Combine(dataDirectory, "updates");
        previews.IsChecked = UpdateVersion.Parse(currentVersion)?.Prerelease.Length > 0;
        var body = new StackPanel { Margin = new Thickness(28), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        body.Children.Add(new TextBlock { Text = "软件更新", FontSize = 26, FontWeight = FontWeights.SemiBold });
        body.Children.Add(new TextBlock { Text = $"当前版本  {currentVersion.Split('+')[0]}", Margin = new Thickness(0, 12, 0, 12) });
        body.Children.Add(new TextBlock { Text = "仅在点击检查或下载时连接 GitHub。更新请求不包含截图、OCR、剪贴板或历史内容。",
            TextWrapping = TextWrapping.Wrap });
        var source = new TextBlock { Text = "下载来源：" + GitHubUpdateClient.Repository, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        source.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush"); body.Children.Add(source);
        body.Children.Add(previews);
        var actions = new WrapPanel();
        foreach (var button in new[] { check, download, open, cancel })
        {
            button.Margin = new Thickness(0, 0, 8, 8); button.MinHeight = 36;
            AutomationProperties.SetName(button, (string)button.Content); actions.Children.Add(button);
        }
        check.Style = UiTheme.Style("PrimaryButton");
        body.Children.Add(actions); body.Children.Add(progress); body.Children.Add(status);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        body.Children.Add(new TextBlock { Text = "下载完成会校验 SHA256。请退出旧版后，将 ZIP 完整解压到新文件夹，运行其中的 SnapFusion.exe；原版本和本地数据保留。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 20) });
        body.Children.Add(notes);
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        check.Click += async (_, _) => await RunAsync(async (client, token) =>
        {
            package = null; download.IsEnabled = false;
            notes.Text = ""; status.Text = "正在检查 GitHub Release…";
            package = await client.CheckAsync(currentVersion, previews.IsChecked == true, token);
            status.Text = package is null ? "当前已是所选更新通道的最新版本。" :
                $"发现{(package.IsPrerelease ? "预览" : "正式")}版本 {package.Version} · {package.Size / 1048576d:F1} MB";
            notes.Text = package?.Notes ?? "";
        });
        download.Click += async (_, _) =>
        {
            if (package is not { } selected) return;
            await RunAsync(async (client, token) =>
            {
                DownloadedPath = null; open.IsEnabled = false;
                progress.Visibility = Visibility.Visible; progress.Value = 0;
                status.Text = "正在下载更新包…";
                var reporter = new Progress<double>(value =>
                {
                    if (operation is null || operation.IsCancellationRequested) return;
                    progress.Value = value; status.Text = $"正在下载更新包… {value:P0}";
                });
                DownloadedPath = await client.DownloadAsync(selected, directory, reporter, token);
                status.Text = "下载完成，SHA256 校验通过。打开下载位置后完整解压，再退出旧版并启动新版。";
                progress.Value = 1; open.IsEnabled = true;
            });
        };
        cancel.Click += (_, _) => operation?.Cancel();
        open.Click += (_, _) =>
        {
            if (DownloadedPath is not { } path || !File.Exists(path)) { status.Text = "下载文件已不存在，请重新下载。"; return; }
            try { Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true, Arguments = $"/select,\"{path}\"" }); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
            { status.Text = "无法打开下载文件夹。请在本地 SnapFusion 数据目录的 updates 中查看。"; }
        };
        Unloaded += (_, _) => operation?.Cancel();
    }

    private async Task RunAsync(Func<GitHubUpdateClient, CancellationToken, Task> action)
    {
        if (operation is not null) return;
        using var cancellation = new CancellationTokenSource(); operation = cancellation;
        check.IsEnabled = download.IsEnabled = previews.IsEnabled = false; cancel.Visibility = Visibility.Visible;
        try { using var client = createClient(); await action(client, cancellation.Token); }
        catch (OperationCanceledException) { status.Text = cancellation.IsCancellationRequested ? "已取消，当前版本未改动。" : "连接超时，请稍后重试。"; }
        catch (System.Net.Http.HttpRequestException) { status.Text = "无法连接更新服务，或 GitHub 暂时限制请求。请检查网络后重试；离线功能不受影响。"; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { status.Text = "更新数据或文件校验失败，未安装任何内容。请稍后重试或检查下载目录空间。"; }
        finally
        {
            operation = null; check.IsEnabled = previews.IsEnabled = true;
            download.IsEnabled = package is not null; cancel.Visibility = Visibility.Collapsed;
            progress.Visibility = Visibility.Collapsed;
        }
    }
}
