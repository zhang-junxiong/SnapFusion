using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using SnapFusion.App.Services;

namespace SnapFusion.App;

internal sealed class OpenAiSettingsDialog : Window
{
    internal static bool Open(Window? owner, OpenAiConfigurationStore store)
    {
        var dialog = new OpenAiSettingsDialog(store);
        if (owner?.IsVisible == true) dialog.Owner = owner;
        return dialog.ShowDialog() == true;
    }

    private OpenAiSettingsDialog(OpenAiConfigurationStore store)
    {
        Title = "OpenAI 截图助手"; Width = 520; Height = 440;
        MinWidth = 380; MinHeight = 350; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _ = new WindowWorkArea(this, _ => { });
        var panel = new StackPanel { Margin = new Thickness(20) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var intro = UiLayout.Text("OCR 提字和扫码始终离线。只有在 AI 面板核对范围并点击发送，所选文字或截图才会发往 OpenAI。", 14);
        panel.Children.Add(intro);
        var billing = UiLayout.Caption("API 按 OpenAI 账户用量单独计费，不包含在 ChatGPT 订阅中。");
        billing.Margin = new(0, 4, 0, 12); panel.Children.Add(billing);
        var password = new PasswordBox { MaxLength = 4096, Padding = new Thickness(6), MinHeight = 32 };
        AutomationProperties.SetName(password, "OpenAI API Key");
        panel.Children.Add(new Label { Content = "OpenAI API Key", Target = password }); panel.Children.Add(password);
        var keyHelp = UiLayout.Caption(store.IsConfigured ? "已保存密钥；更新模型时可留空。密钥不会回显或导出。" :
            "密钥只保存在本机，由当前 Windows 用户加密，不随设置导出。");
        panel.Children.Add(keyHelp);
        var model = new TextBox { Text = OpenAiConfigurationStore.DefaultModel, MaxLength = 150, MinHeight = 32 };
        AutomationProperties.SetName(model, "OpenAI 模型");
        panel.Children.Add(new Label { Content = "模型", Target = model }); panel.Children.Add(model);
        panel.Children.Add(UiLayout.Caption("填写 API 账户可用且支持图片与结构化输出的模型。"));
        var feedback = UiLayout.Text("", 13);
        feedback.Margin = new(0, 6, 0, 4);
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite); panel.Children.Add(feedback);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var remove = new Button { Content = "移除密钥", IsEnabled = store.IsConfigured, Margin = new(0, 4, 6, 4) };
        remove.SetResourceReference(ForegroundProperty, "DangerBrush");
        var cancel = new Button { Content = "取消", IsCancel = true, Margin = new(0, 4, 6, 4) };
        var save = new Button { Content = "保存 AI 配置", IsDefault = true, Style = UiTheme.Style("PrimaryButton"), Margin = new(0, 4, 0, 4) };
        actions.Children.Add(remove); actions.Children.Add(cancel); actions.Children.Add(save); panel.Children.Add(actions);
        try { model.Text = store.ReadModel() ?? OpenAiConfigurationStore.DefaultModel; }
        catch (Exception ex) when (Expected(ex)) { feedback.Text = "本机配置无法读取。可重新输入密钥并保存。"; }
        remove.Click += (_, _) =>
        {
            try { store.Remove(); DialogResult = true; }
            catch (Exception ex) when (Expected(ex)) { feedback.Text = "移除未完成，请检查本机配置目录的权限后重试。"; }
        };
        save.Click += (_, _) =>
        {
            try
            {
                var key = password.Password.Trim();
                if (key.Length == 0) store.UpdateModel(model.Text.Trim());
                else store.Save(key, model.Text.Trim());
                DialogResult = true;
            }
            catch (ArgumentException ex) { feedback.Text = ex.ParamName == "model" ? "模型名称格式不正确。" : "请输入有效的 API Key。"; }
            catch (InvalidOperationException) { feedback.Text = "尚未配置，请先输入 API Key。"; }
            catch (Exception ex) when (Expected(ex)) { feedback.Text = "无法安全保存配置，请检查 Windows 用户或目录权限；不会改为明文存储。"; }
        };
        Closed += (_, _) => password.Clear();
    }

    private static bool Expected(Exception e) => e is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException;
}
