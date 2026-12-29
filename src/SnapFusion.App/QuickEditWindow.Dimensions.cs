using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App;

public sealed partial class QuickEditWindow
{
    private Button? sizeAction;

    private void CreateSizeAction()
    {
        sizeAction = new Button { Content = rangeLabel, Padding = new Thickness(7, 3, 7, 3),
            ToolTip = "输入宽高（Ctrl+R） · 方向键移动，Shift + 方向键调整大小" };
        AutomationProperties.SetName(sizeAction, "输入精确尺寸");
        sizeAction.Click += (_, _) => EditDimensions();
        propertyStrip.Children.Add(sizeAction);
    }

    internal static PixelRect? ExactRange(PixelRect source, PixelRect current, string width, string height)
    {
        if (!int.TryParse(width.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int w) ||
            !int.TryParse(height.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int h) ||
            w < 1 || h < 1 || w > source.Width || h > source.Height) return null;
        return new PixelRect(Math.Clamp(current.X, source.X, source.Right - w),
            Math.Clamp(current.Y, source.Y, source.Bottom - h), w, h);
    }

    private void EditDimensions()
    {
        if (finished || IsOutputPending || dragging || pendingCrop is not null || recognitionOpen) return;
        var bounds = session.Source.Bounds;
        var initial = session.OutputBounds;
        var dialog = new Window
        {
            Title = "选区尺寸", Owner = this, ShowInTaskbar = false, Topmost = Topmost,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 350, SizeToContent = SizeToContent.Height
        };
        var body = new StackPanel { Margin = new(18) };
        dialog.Content = body;
        var row = new WrapPanel();
        body.Children.Add(row);
        TextBox SizeInput(string name, int value)
        {
            var input = new TextBox { Width = 108, MaxLength = 6, Text = value.ToString(CultureInfo.InvariantCulture) };
            AutomationProperties.SetName(input, name);
            row.Children.Add(new Label { Content = name, Target = input });
            row.Children.Add(input);
            return input;
        }
        var width = SizeInput("宽", initial.Width);
        var height = SizeInput("高", initial.Height);
        var hint = UiLayout.Caption("");
        hint.Margin = new(0, 12, 0, 14);
        body.Children.Add(hint);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var apply = new Button { Content = "应用", IsDefault = true, MinWidth = 76 };
        apply.SetResourceReference(StyleProperty, "PrimaryButton");
        actions.Children.Add(new Button { Content = "取消", IsCancel = true, Margin = new(0, 0, 10, 0) });
        actions.Children.Add(apply);
        body.Children.Add(actions);
        PixelRect? result = null;
        void Validate()
        {
            result = ExactRange(bounds, initial, width.Text, height.Text);
            apply.IsEnabled = result.HasValue;
            hint.Text = result is not { } target ? $"请输入正整数，最大 {bounds.Width} × {bounds.Height} 像素。"
                : target.Origin == initial.Origin ? "按屏幕实际像素调整，保留左上角和已有标注。"
                : "靠近屏幕边缘，将向内移动选区以保留指定尺寸。";
        }
        width.TextChanged += (_, _) => Validate();
        height.TextChanged += (_, _) => Validate();
        apply.Click += (_, _) => dialog.DialogResult = true;
        dialog.Loaded += (_, _) => { width.Focus(); width.SelectAll(); };
        Validate();
        bool previous = suppressDeactivate;
        suppressDeactivate = true;
        try
        {
            if (dialog.ShowDialog() == true && result is { } chosen && !finished && session.OutputBounds == initial)
                ApplyRange(chosen);
        }
        finally
        {
            suppressDeactivate = previous;
            if (!finished) Keyboard.Focus(this);
        }
    }
}
