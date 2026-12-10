using System.ComponentModel;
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
    private readonly Button update = new() { Content = "更新并重启", IsEnabled = false };
    private readonly Button cancel = new() { Content = "取消", Visibility = Visibility.Collapsed };
    private readonly TextBlock status = new() { Text = "尚未检查更新。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 12) };
    private readonly TextBlock notes = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar progress = new() { Height = 5, Minimum = 0, Maximum = 1, Visibility = Visibility.Collapsed };
    private readonly CheckBox previews = new() { Content = "包含预览版本", Margin = new Thickness(0, 14, 0, 18) };
    private readonly string directory;
    private readonly Func<GitHubUpdateClient> createClient;
    private readonly Func<string, UpdatePackage, CancellationToken, Task<string?>> install;
    private readonly string currentVersion;
    private UpdatePackage? package;
    private string? downloadedPath, downloadedHash;
    private CancellationTokenSource? operation;
    private bool restarting;

    public UpdateView(string dataDirectory) : this(dataDirectory,
        typeof(UpdateView).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0",
        () => new GitHubUpdateClient()) { }

    internal UpdateView(string dataDirectory, string currentVersion, Func<GitHubUpdateClient> createClient,
        Func<string, UpdatePackage, CancellationToken, Task<string?>>? install = null)
    {
        this.createClient = createClient; this.currentVersion = currentVersion;
        this.install = install ?? PrepareAndRestartAsync;
        directory = Path.Combine(dataDirectory, "updates");
        previews.IsChecked = UpdateVersion.Parse(currentVersion)?.Prerelease.Length > 0;
        var body = new StackPanel { Margin = new Thickness(28), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        body.Children.Add(new TextBlock { Text = "软件更新", FontSize = 26, FontWeight = FontWeights.SemiBold });
        body.Children.Add(new TextBlock { Text = $"当前版本  {currentVersion.Split('+')[0]}", Margin = new Thickness(0, 12, 0, 12) });
        body.Children.Add(new TextBlock { Text = "点击「更新并重启」后，SnapFusion 会下载并校验更新、关闭当前版本，再从原位置启动新版。设置和截图历史保留。",
            TextWrapping = TextWrapping.Wrap });
        var source = new TextBlock { Text = "下载来源：" + GitHubUpdateClient.Repository, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        source.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush"); body.Children.Add(source);
        body.Children.Add(previews);
        var actions = new WrapPanel();
        foreach (var button in new[] { check, update, cancel })
        {
            button.Margin = new Thickness(0, 0, 8, 8); button.MinHeight = 36;
            AutomationProperties.SetName(button, (string)button.Content); actions.Children.Add(button);
        }
        update.Style = UiTheme.Style("PrimaryButton");
        body.Children.Add(actions); body.Children.Add(progress); body.Children.Add(status);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        body.Children.Add(notes);
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        if (InPlaceUpdate.ReadLastFailure() is { Length: > 0 } failure) status.Text = failure;
        check.Click += async (_, _) => await RunAsync(CheckAsync);
        update.Click += async (_, _) => await RunAsync(UpdateAsync);
        cancel.Click += (_, _) => operation?.Cancel();
        previews.Click += (_, _) =>
        {
            package = null; update.IsEnabled = false; notes.Text = "";
            status.Text = "更新通道已切换，请重新检查更新。";
        };
        Unloaded += (_, _) =>
        {
            operation?.Cancel();
            // Completed packages remain available for a retry after leaving this page or restarting.
        };
    }

    private async Task CheckAsync(GitHubUpdateClient client, CancellationToken token)
    {
        package = null; notes.Text = ""; status.Text = "正在检查 GitHub Release…";
        package = await client.CheckAsync(currentVersion, previews.IsChecked == true, token);
        if (!string.Equals(downloadedHash, package?.Sha256, StringComparison.OrdinalIgnoreCase)) ForgetDownload();
        status.Text = package is null ? "当前已是所选更新通道的最新版本。" :
            $"发现{(package.IsPrerelease ? "预览" : "正式")}版本 {package.Version} · {package.Size / 1048576d:F1} MB";
        notes.Text = package?.Notes ?? "";
    }

    private async Task UpdateAsync(GitHubUpdateClient client, CancellationToken token)
    {
        if (package is not { } selected) return;
        progress.Visibility = Visibility.Visible;
        if (downloadedPath is null)
        {
            status.Text = "正在检查已下载的更新…";
            downloadedPath = await GitHubUpdateClient.FindCachedPackageAsync(selected, directory, token);
            if (downloadedPath is not null) downloadedHash = selected.Sha256;
        }
        if (!File.Exists(downloadedPath) || !string.Equals(downloadedHash, selected.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            ForgetDownload(); progress.Value = 0; status.Text = "正在下载更新…";
            var reporter = new Progress<double>(value =>
            {
                if (operation?.Token != token || token.IsCancellationRequested || downloadedPath is not null) return;
                progress.Value = value; status.Text = $"正在下载更新… {value:P0}";
            });
            downloadedPath = await client.DownloadAsync(selected, directory, reporter, token);
            downloadedHash = selected.Sha256;
        }

        token.ThrowIfCancellationRequested();
        progress.IsIndeterminate = true;
        status.Text = "SHA256 校验通过，正在准备更新…";
        var delayReason = await install(downloadedPath!, selected, token);
        if (delayReason is not null) { status.Text = delayReason; return; }
        restarting = true;
        ForgetDownload();
        status.Text = "即将从原位置启动新版…";
    }

    private async Task<string?> PrepareAndRestartAsync(string path, UpdatePackage selected, CancellationToken token)
    {
        if (Window.GetWindow(this) is not WorkbenchWindow workbench)
            throw new InvalidOperationException("请从 SnapFusion 主窗口打开软件更新。");
        if (workbench.UpdateBlocker() is { } busy) return busy;
        using var prepared = await InPlaceUpdate.PrepareAsync(path, selected, token);
        token.ThrowIfCancellationRequested();
        return await workbench.RestartForUpdateAsync(async () =>
        {
            await prepared.StartAsync(token);
            // Application shutdown can end this dispatcher before the outer await resumes.
            ForgetDownload();
        });
    }

    private void ForgetDownload()
    {
        var path = downloadedPath;
        downloadedPath = downloadedHash = null;
        if (path is null) return;
        try
        {
            var folder = Directory.GetParent(path);
            if (folder?.Parent is not { } root || !root.FullName.Equals(Path.GetFullPath(directory), StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParseExact(folder.Name, "N", out _) || !folder.Exists || !File.Exists(path) ||
                root.Attributes.HasFlag(FileAttributes.ReparsePoint) || folder.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return;
            File.Delete(path);
            Directory.Delete(folder.FullName);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async Task RunAsync(Func<GitHubUpdateClient, CancellationToken, Task> action)
    {
        if (operation is not null || restarting) return;
        using var cancellation = new CancellationTokenSource(); operation = cancellation;
        check.IsEnabled = update.IsEnabled = previews.IsEnabled = false; cancel.Visibility = Visibility.Visible;
        try { using var client = createClient(); await action(client, cancellation.Token); }
        catch (OperationCanceledException) { status.Text = cancellation.IsCancellationRequested ? "已取消更新，可以继续使用当前版本。" : "连接超时，请稍后重试。"; }
        catch (System.Net.Http.HttpRequestException) { status.Text = "无法连接 GitHub 更新服务，请检查网络后重试。"; }
        catch (InvalidDataException) { ForgetDownload(); status.Text = "更新包校验失败，请重新检查并下载更新。"; }
        catch (UnauthorizedAccessException) { status.Text = "当前账户无法写入程序目录或更新缓存。请检查目录权限后重试。"; }
        catch (Exception error) when (error is IOException or Win32Exception or TimeoutException or InvalidOperationException or System.Text.Json.JsonException)
        { status.Text = "未能完成更新。请检查磁盘空间及程序文件占用后重试。"; }
        finally
        {
            operation = null; check.IsEnabled = previews.IsEnabled = !restarting;
            update.IsEnabled = !restarting && package is not null; cancel.Visibility = Visibility.Collapsed;
            progress.IsIndeterminate = false; progress.Visibility = Visibility.Collapsed;

        }
    }
}
