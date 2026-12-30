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
    private readonly Button check = new() { Content = UiText.T("检查更新") };
    private readonly Button update = new() { Content = UiText.T("更新并重启"), IsEnabled = false };
    private readonly Button cancel = new() { Content = UiText.T("取消"), Visibility = Visibility.Collapsed };
    private readonly TextBlock status = new() { Text = UiText.T("尚未检查更新。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 12) };
    private readonly TextBlock notes = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar progress = new() { Height = 5, Minimum = 0, Maximum = 1, Visibility = Visibility.Collapsed };
    private readonly CheckBox previews = new() { Content = UiText.T("包含预览版本"), Margin = new Thickness(0, 14, 0, 18) };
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
        var body = new StackPanel { Margin = new Thickness(20, 16, 20, 10), MaxWidth = 820 };
        var title = UiLayout.PageTitle(UiText.T("软件更新"));
        title.Margin = new Thickness(0, 0, 0, 14);
        body.Children.Add(title);
        var panel = new StackPanel();
        var version = UiLayout.Text($"当前版本  {currentVersion.Split('+')[0]}", 15);
        version.FontWeight = FontWeights.SemiBold;
        panel.Children.Add(version);
        var source = UiLayout.Caption("下载来源：" + GitHubUpdateClient.Repository);
        source.Margin = new Thickness(0, 5, 0, 0);
        panel.Children.Add(source);
        panel.Children.Add(previews);
        UiTheme.SetButtonIcon(check, "refresh");
        UiTheme.SetButtonIcon(update, "download");
        var actions = new WrapPanel();
        foreach (var button in new[] { check, update, cancel })
        {
            button.Margin = new Thickness(0, 0, 8, 8); button.MinHeight = 36;
            AutomationProperties.SetName(button, (string)button.Content); actions.Children.Add(button);
        }
        EmphasizeAvailableAction();
        AutomationProperties.SetName(progress, UiText.T("更新下载进度"));
        panel.Children.Add(actions); panel.Children.Add(progress); panel.Children.Add(status);
        status.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(UiLayout.Card(panel));
        var hint = UiLayout.Caption("点击“更新并重启”后，程序会下载、校验更新并从原位置重启。设置和截图历史会保留。");
        hint.Margin = new Thickness(0, 10, 0, 14);
        body.Children.Add(hint);
        var release = new Button { Content = UiText.T("查看 GitHub 发布页"), HorizontalAlignment = HorizontalAlignment.Left,
            Style = UiTheme.Style("GhostButton"), Margin = new Thickness(0, 0, 0, 8) };
        release.Click += (_, _) =>
        {
            // Only navigate to our fixed download repository, never to URLs in release text.
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(GitHubUpdateClient.ReleasesUrl) { UseShellExecute = true }); }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException)
            { status.Text = "无法打开浏览器，请检查默认浏览器设置。"; }
        };
        body.Children.Add(release);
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
            EmphasizeAvailableAction();
            status.Text = "更新通道已切换，请重新检查更新。";
        };
        Unloaded += (_, _) =>
        {
            operation?.Cancel();
            // Completed packages remain available for a retry after leaving this page or restarting.
        };
    }

    private void EmphasizeAvailableAction()
    {
        var primary = package is null ? check : update;
        var secondary = package is null ? update : check;
        primary.Style = UiTheme.Style("PrimaryButton");
        secondary.ClearValue(StyleProperty);
    }

    private async Task CheckAsync(GitHubUpdateClient client, CancellationToken token)
    {
        package = null; notes.Text = ""; status.Text = UiText.T("正在检查 GitHub Release…");
        package = await client.CheckAsync(currentVersion, previews.IsChecked == true, token);
        if (!string.Equals(downloadedHash, package?.Sha256, StringComparison.OrdinalIgnoreCase)) ForgetDownload();
        status.Text = package is null ? UiText.T("当前已是所选更新通道的最新版本。") :
            $"发现{(package.IsPrerelease ? "预览" : "正式")}版本 {package.Version} · {package.Size / 1048576d:F1} MiB";
        if (package?.Delta is { } delta)
            status.Text += $" · 可用增量 {delta.Size / 1048576d:F1} MiB，失败自动改用完整包";
        notes.Text = PlainReleaseNotes(package?.Notes);
    }

    internal static string PlainReleaseNotes(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        var lines = markdown.ReplaceLineEndings("\n").Split('\n');
        return string.Join(Environment.NewLine, lines.Select(line =>
        {
            string text = line.Trim().TrimStart('#').TrimStart();
            if (text.StartsWith("- ", StringComparison.Ordinal) || text.StartsWith("* ", StringComparison.Ordinal))
                text = "• " + text[2..];
            return text.Replace("**", "").Replace("`", "");
        })).Trim();
    }

    internal static string DownloadStatus(long bytes, long total)
    {
        string size = total switch
        {
            >= 1048576 => $"{bytes / 1048576d:F1} / {total / 1048576d:F1} MiB",
            >= 1024 => $"{bytes / 1024d:F1} / {total / 1024d:F1} KiB",
            _ => $"{bytes} / {total} B"
        };
        return bytes == total ? $"下载完成 · {size} · 100% · 正在校验 SHA-256…"
            : $"正在下载更新 · {size} · {bytes * 100 / total}%";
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
            ForgetDownload(); progress.Value = 0;
            status.Text = selected.Delta is null ? DownloadStatus(0, selected.Size) : "正在准备增量更新…";
            var reporter = new Progress<UpdateTransfer>(value =>
            {
                if (operation?.Token != token || token.IsCancellationRequested || downloadedPath is not null) return;
                progress.Value = value.Bytes / (double)value.Total;
                status.Text = value.Stage switch
                {
                    TransferStage.Rebuilding => $"正在本机还原完整包 · {value.Bytes * 100 / value.Total}% · 完成后校验 SHA-256",
                    TransferStage.Delta => "增量包 · " + DownloadStatus(value.Bytes, value.Total),
                    TransferStage.Fallback => "增量不可用，改用完整包 · " + DownloadStatus(value.Bytes, value.Total),
                    _ => DownloadStatus(value.Bytes, value.Total)
                };
            });
            downloadedPath = await client.DownloadBestAsync(selected, directory, AppContext.BaseDirectory, reporter, token);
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
            EmphasizeAvailableAction();
            progress.IsIndeterminate = false; progress.Visibility = Visibility.Collapsed;

        }
    }
}
