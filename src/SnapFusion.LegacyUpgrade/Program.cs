using System.ComponentModel;
using SnapFusion.Infrastructure;

namespace SnapFusion.LegacyUpgrade;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new UpgradeForm());
    }
}

internal sealed class UpgradeForm : Form
{
    readonly TextBox path = new() { ReadOnly = true, Dock = DockStyle.Fill };
    readonly Button browse = new() { Text = "选择程序…", AutoSize = true };
    readonly Button upgrade = new() { Text = "升级并打开新版", AutoSize = true, Enabled = false };
    readonly Button cancel = new() { Text = "取消", AutoSize = true, Enabled = false };
    readonly ProgressBar bar = new() { Dock = DockStyle.Fill };
    readonly Label status = new() { AutoSize = true, MaximumSize = new Size(510, 0) };
    LegacyInstallation? selected;
    CancellationTokenSource? operation;
    bool completing;

    internal UpgradeForm()
    {
        Text = "SnapFusion · 旧版升级";
        Font = new Font("Microsoft YaHei UI", 9);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var panel = new TableLayoutPanel { AutoSize = true, Padding = new Padding(18), ColumnCount = 2 };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 400));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.Controls.Add(new Label { Text = "要升级的 SnapFusion", AutoSize = true }, 0, 0);
        panel.Controls.Add(path, 0, 1);
        panel.Controls.Add(browse, 1, 1);
        var actions = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 8, 0, 8) };
        actions.Controls.Add(upgrade);
        actions.Controls.Add(cancel);
        panel.Controls.Add(actions, 0, 2);
        panel.SetColumnSpan(actions, 2);
        panel.Controls.Add(bar, 0, 3);
        panel.SetColumnSpan(bar, 2);
        status.Margin = new Padding(3, 10, 3, 0);
        panel.Controls.Add(status, 0, 4);
        panel.SetColumnSpan(status, 2);
        Controls.Add(panel);
        AcceptButton = upgrade;
        Shown += (_, _) =>
        {
            try { SelectInstallation(LegacyInstallation.Find()); }
            catch (Exception e) when (Recoverable(e)) { SelectInstallation(null); }
        };
        browse.Click += (_, _) =>
        {
            using var picker = new OpenFileDialog
            {
                Title = "选择现有 SnapFusion 的主程序",
                Filter = "SnapFusion 主程序|SnapFusion.exe", CheckFileExists = true
            };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            try { SelectInstallation(LegacyInstallation.Read(picker.FileName)); }
            catch (Exception e) when (Recoverable(e))
            {
                SelectInstallation(null);
                status.Text = "无法确认这个目录的版本，请选择原程序目录内的 SnapFusion.exe。";
            }
        };
        upgrade.Click += async (_, _) => await UpgradeAsync();
        cancel.Click += (_, _) => operation?.Cancel();
        FormClosing += (_, e) =>
        {
            if (completing || operation is null) return;
            operation.Cancel();
            e.Cancel = true;
            status.Text = "正在取消…";
        };
    }

    void SelectInstallation(LegacyInstallation? app)
    {
        selected = app;
        path.Text = app?.Exe ?? "";
        upgrade.Enabled = app is not null && app.Version.CompareTo(LegacyPackage.TargetVersion) < 0;
        status.Text = app is null ? "点「选择程序…」找到需要升级的 SnapFusion.exe。"
            : upgrade.Enabled ? $"从 {app.Version} 更新到 {LegacyPackage.Version}。设置和截图历史将保留。"
            : $"已是 {app.Version}。后续版本请在软件内点击「软件更新」。";
    }

    async Task UpgradeAsync()
    {
        if (operation is not null || selected is not { } app) return;
        using var cts = new CancellationTokenSource();
        operation = cts;
        browse.Enabled = upgrade.Enabled = false;
        cancel.Enabled = true;
        bar.Value = 0;
        try
        {
            EnsureOlder(app);
            var package = LegacyPackage.Read();
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnapFusion", "updates");
            status.Text = "正在核对本机已下载的更新包…";
            var cached = await LegacyPackage.FindLocalAsync(package, AppContext.BaseDirectory, directory, cts.Token);
            if (cached is null)
            {
                status.Text = "正在从 GitHub 下载官方更新包…";
                using var client = new GitHubUpdateClient();
                var progress = new Progress<double>(v =>
                {
                    if (operation == cts && !cts.IsCancellationRequested) bar.Value = Math.Clamp((int)(100 * v), 0, 100);
                });
                cached = await client.DownloadAsync(package, directory, progress, cts.Token);
            }
            bar.Value = 100;
            status.Text = "正在准备已校验的程序文件…";
            using var prepared = await InPlaceUpdate.PrepareAsync(cached, package, app.Directory, cts.Token);
            if (app.IsRunning())
            {
                status.Text = "请保存正在处理的内容，从系统托盘右键退出正在运行的 SnapFusion。退出后会自动继续。";
                while (app.IsRunning()) await Task.Delay(500, cts.Token);
            }
            EnsureOlder(app);
            cts.Token.ThrowIfCancellationRequested();
            cancel.Enabled = false;
            status.Text = "正在更新原程序目录，随后会打开新版…";
            await prepared.StartAsync(cts.Token);
            completing = true;
            Close();
        }
        catch (OperationCanceledException) { status.Text = cts.IsCancellationRequested ? "已取消，可重新开始升级。" : "下载超时，请重试。"; }
        catch (HttpRequestException) { status.Text = "连接 GitHub 失败，请检查网络后重试。"; }
        catch (Exception e) when (Recoverable(e))
        {
            status.Text = e is UnauthorizedAccessException ? "当前账户无权写入该目录。请联系该安装的管理员。"
                : "升级未完成。" + e.Message;
        }
        finally
        {
            operation = null;
            if (!completing)
            {
                cancel.Enabled = false;
                browse.Enabled = true;
                upgrade.Enabled = true;
            }
        }
    }

    static void EnsureOlder(LegacyInstallation app)
    {
        var current = LegacyInstallation.Read(app.Exe);
        if (current.Version.CompareTo(LegacyPackage.TargetVersion) >= 0)
            throw new InvalidDataException($"当前程序已是 {current.Version}。请通过软件内的「软件更新」获取后续版本。");
    }

    static bool Recoverable(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException
        or InvalidOperationException or BadImageFormatException or Win32Exception or System.Security.SecurityException;
}