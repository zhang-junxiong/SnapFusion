using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SnapFusion.Infrastructure;

namespace SnapFusion.App;

public sealed partial class SettingsView
{
    private FrameworkElement BuildTransfer(AppSettings current, Func<AppSettings, Task<string?>> apply,
        string directory, TabControl tabs, Button save, Button cancel, TextBlock message)
    {
        var body = new StackPanel();
        body.Children.Add(Help(UiText.T("迁移已保存的截图、标注、快捷键和外观设置。保留本机开机启动、隐私和存储策略，不包含密钥、历史图片及贴图。")));
        var actions = new WrapPanel { Margin = new(0,6,0,0) };
        body.Children.Add(actions);
        var backup = Path.Combine(directory, "before-import.json");
        void Add(string title, Func<Task> run)
        {
            var button = new Button { Content = title, Margin = new(0, 0, 8, 6), MinHeight = 32 };
            actions.Children.Add(button);
            button.Click += async (_, _) =>
            {
                if (IsSaving) return;
                try
                {
                    IsSaving = true;
                    tabs.IsEnabled = save.IsEnabled = cancel.IsEnabled = false;
                    await run();
                }
                catch (JsonException) { message.Text = "无法解析设置文件，请检查 JSON 格式和字段类型。"; }
                catch (InvalidDataException e) { message.Text = e.Message; }
                catch (Exception e) when (e is not OutOfMemoryException)
                { message.Text = "操作未完成。请检查文件权限、可用空间，导出时请使用新文件名。"; }
                finally { IsSaving = false; tabs.IsEnabled = save.IsEnabled = cancel.IsEnabled = true; }
            };
        }
        async Task Confirm(AppSettings incoming, string title)
        {
            string[] differences = PortableSettings.Changes(current, incoming);
            if (differences.Length == 0) { message.Text = "可迁移的设置没有变化。"; return; }
            string text = "将更改 " + string.Join("、", differences) +
                "。\n\n确认后立即应用，并用当前已保存设置更新本机备份。此页尚未保存的输入会被替换。";
            if (MessageBox.Show(Window.GetWindow(this),text,title,MessageBoxButton.OKCancel,
                MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            if (await PortableSettings.ApplyWithBackupAsync(backup,current,() => apply(incoming)) is { } error)
            { message.Text = error; return; }
            IsSaving = false;
            CloseRequested?.Invoke(true);
        }
        Add(UiText.T("导入设置…"), async () =>
        {
            var dialog = new OpenFileDialog { Title = "导入 SnapFusion 设置", Filter = "JSON 文件|*.json" };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true)
                await Confirm(await Task.Run(() => PortableSettings.Read(dialog.FileName,current)), "确认导入设置");
        });
        Add(UiText.T("导出设置…"), async () =>
        {
            var dialog = new SaveFileDialog { Title = "导出已保存的设置", Filter = "JSON 文件|*.json",
                FileName = $"SnapFusion-settings-{DateTime.Now:yyyyMMdd-HHmmss}.json", AddExtension = true, DefaultExt = ".json" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            if (File.Exists(dialog.FileName)) { message.Text = "请使用新文件名，已有文件已保留。"; return; }
            await Task.Run(() => PortableSettings.Write(dialog.FileName,current));
            message.Text = "已导出设置。密钥及本机数据未导出。";
        });
        Add(UiText.T("恢复上次备份"), async () =>
        {
            if (!File.Exists(backup)) { message.Text = "还没有导入或重置前的备份。"; return; }
            await Confirm(await Task.Run(() => PortableSettings.Read(backup,current)), "确认恢复备份");
        });
        Add(UiText.T("恢复默认"), () => Confirm(PortableSettings.Import(PortableSettings.Export(new()),current), "恢复可迁移设置的默认值"));
        var transfer=UiLayout.Details(UiText.T("配置维护：导入、导出与恢复默认"),body);
        System.Windows.Automation.AutomationProperties.SetAutomationId(transfer,"Settings.Transfer");
        return transfer;
    }
}
