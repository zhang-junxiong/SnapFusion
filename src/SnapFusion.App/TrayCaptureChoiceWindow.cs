using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.App;

internal sealed class TrayCaptureChoiceWindow : Window
{
    internal TrayCaptureMode Mode { get; private set; }
    internal bool RememberMode { get; private set; }

    internal TrayCaptureChoiceWindow(AppSettings settings, bool shortcutUnavailable, bool sessionOnly,
        Func<Hotkey, string?> applyShortcut)
    {
        Title = "托盘截图 · SnapFusion";
        Width = 440;
        MaxWidth = Math.Max(260, SystemParameters.WorkArea.Width - 20);
        MaxHeight = Math.Max(200, SystemParameters.WorkArea.Height - 20);
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var panel = new StackPanel { Margin = new(18) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(new TextBlock
        {
            Text = sessionOnly ? "选择后立即截图，本次运行会记住这个方式。" : "选择后立即截图，下次从托盘截图会沿用这个方式。",
            TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 12)
        });
        var choices = new WrapPanel();
        panel.Children.Add(choices);
        AddChoice(TrayCaptureMode.Copy, "框选后复制", "松开鼠标即复制到剪贴板");
        AddChoice(TrayCaptureMode.Annotate, "框选后标注", "松开鼠标后显示标注工具");

        void AddChoice(TrayCaptureMode mode, string label, string hint)
        {
            var button = new Button { Content = label, ToolTip = hint, Margin = new(0, 0, 8, 6),
                MinHeight = 38, Padding = new(12, 4, 12, 4), IsDefault = settings.TrayCapture == mode };
            if (button.IsDefault) button.Style = UiTheme.Style("PrimaryButton");
            button.Click += (_, _) => { Mode = mode; RememberMode = true; DialogResult = true; };
            choices.Children.Add(button);
        }

        if (settings.CaptureHotkeyEnabled)
        {
            var options = new StackPanel();
            var defaults = new AppSettings();
            var editor = new SettingsView.HotkeyEditor("截图快捷键", "录制新的全局截图组合", true,
                settings.CaptureModifiers, settings.CaptureKey, defaults.CaptureModifiers, defaults.CaptureKey, showEnabled: false);
            options.Children.Add(editor.View);
            var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 3, 0, 8) };
            AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
            feedback.Text = shortcutUnavailable ? "当前组合已被占用。录制新组合后可在这里试截，也可以直接选择上方的截图方式。" : "试截会打开全局截图快捷键使用的标注选区。";
            options.Children.Add(feedback);
            var test = new Button { Content = "应用快捷键并试截", HorizontalAlignment = HorizontalAlignment.Left };
            test.Click += (_, _) =>
            {
                string? error = applyShortcut(new Hotkey(editor.Modifiers, editor.VirtualKey));
                if (error is not null) { feedback.Text = error; return; }
                // Exercise the same capture behavior as the primary global shortcut.
                Mode = TrayCaptureMode.Annotate;
                DialogResult = true;
            };
            options.Children.Add(test);
            panel.Children.Add(new Expander { Header = shortcutUnavailable ? "截图快捷键已被占用" : "更换或试用截图快捷键",
                IsExpanded = shortcutUnavailable, Content = options, Margin = new(0, 6, 0, 8) });
        }

        panel.Children.Add(new Button { Content = "取消", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right });
    }
}
