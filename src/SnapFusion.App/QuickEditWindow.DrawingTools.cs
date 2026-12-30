using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;

namespace SnapFusion.App;

public sealed partial class QuickEditWindow
{
    private static readonly (InlineTool Tool, string Name, string Icon)[] DrawingTools =
    [
        (InlineTool.Select, "选择/移动", "move"), (InlineTool.Rectangle, "矩形", "rectangle"),
        (InlineTool.Ellipse, "椭圆", "ellipse"), (InlineTool.Arrow, "箭头", "arrow"),
        (InlineTool.Pen, "画笔", "pen"), (InlineTool.Text, "文字", "text"),
        (InlineTool.Mosaic, "马赛克", "mosaic"), (InlineTool.Number, "编号", "number"),
        (InlineTool.Highlighter, "荧光笔", "highlighter")
    ];

    private readonly WrapPanel toolMenu = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(2, 5, 2, 2) };
    private readonly Button moreToolsButton;
    private string ordinaryColor = DefaultColor;
    private string highlighterColor = "#FACC15";
    private double highlighterWidth = 16;
    private bool selectedHighlightStyle;

    private void LoadPinnedTools(string? saved)
    {
        var selected = saved?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (kind, _, _) in DrawingTools)
            toolButtons[kind].Visibility = kind == InlineTool.Select || selected is null || selected.Contains(kind.ToString())
                ? Visibility.Visible : Visibility.Collapsed;
    }

    // This panel shares the shaped toolbar window, including its work-area clamping and
    // hit-test region. It stays open while the pointer travels from the button to a choice.
    private void ToggleToolMenu()
    {
        if (IsOutputPending || finished) return;
        if (toolMenu.Visibility == Visibility.Visible) CloseToolMenu();
        else
        {
            if (toolMenu.Children.Count == 0) BuildToolMenu();
            thicknessBox.IsDropDownOpen = fontSizeBox.IsDropDownOpen = fontFamilyBox.IsDropDownOpen = false;
            toolMenu.Visibility = Visibility.Visible;
            propertyBand.Visibility = Visibility.Collapsed;
            AutomationProperties.SetItemStatus(moreToolsButton, "已展开");
        }
        RefreshLayout();
    }

    private void CloseToolMenu()
    {
        if (toolMenu.Visibility != Visibility.Visible) return;
        toolMenu.Visibility = Visibility.Collapsed;
        UpdatePropertyStrip();
        AutomationProperties.SetItemStatus(moreToolsButton, string.Empty);
    }

    private void BuildToolMenu()
    {
        foreach (var (kind, name, _) in DrawingTools.Where(item => item.Tool != InlineTool.Select))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2) };
            var choose = new Button { Content = UiText.T(name), MinWidth = 56, MinHeight = 28, Padding = new Thickness(4, 1, 4, 1) };
            AutomationProperties.SetName(choose, "使用" + name);
            choose.Click += (_, _) => { SelectTool(kind); Keyboard.Focus(this); };
            var pin = new CheckBox
            {
                Content = UiText.T("固定"), IsChecked = toolButtons[kind].Visibility == Visibility.Visible,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 0), ToolTip = "在主工具栏显示" + name
            };
            AutomationProperties.SetName(pin, UiText.T("固定") + name);
            pin.Click += (_, _) =>
            {
                toolButtons[kind].Visibility = pin.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                var pinned = DrawingTools.Where(item => item.Tool != InlineTool.Select &&
                    toolButtons[item.Tool].Visibility == Visibility.Visible).Select(item => item.Tool.ToString());
                services.RememberPinnedTools?.Invoke(string.Join(",", pinned));
                RefreshLayout();
            };
            row.Children.Add(choose);
            row.Children.Add(pin);
            toolMenu.Children.Add(row);
        }
        var workflows = new Button { Content = UiText.T("截图工作流…"), Margin = new Thickness(2,5,2,2), MinHeight = 28 };
        workflows.Click += async (_,_) => { CloseToolMenu(); await BeginOperation(InlineEditOutcomeKind.Workflow); };
        toolMenu.Children.Add(workflows);
    }

    private void ConfigurePropertyPopup(ComboBox box)
    {
        if (box.Template?.FindName("PART_Popup", box) is not Popup popup) return;
        popup.PlacementTarget = box;
        popup.PopupAnimation = PopupAnimation.None;
        if (popup.Child is Border border) border.Margin = new Thickness(0);
        popup.CustomPopupPlacementCallback = (popupSize, targetSize, _) =>
        {
            if (PresentationSource.FromVisual(box) is null || toolbarWorkArea.IsEmpty)
                return [new CustomPopupPlacement(new Point(0, targetSize.Height), PopupPrimaryAxis.Horizontal)];
            var anchor = box.PointToScreen(new Point());
            // WPF passes device-space target/child bounds to its custom placement
            // callback and adds our offset directly to the target's screen position.
            return [new CustomPopupPlacement(PropertyPopupOffset(anchor, targetSize, popupSize, toolbarWorkArea,
                selection: session.OutputBounds, preferAbove: toolbarGrowsUp), PopupPrimaryAxis.Horizontal)];
        };
        popup.Placement = PlacementMode.Custom;
    }

    internal static Point PropertyPopupOffset(Point anchor, Size target, Size popup, PixelRect work,
        double scaleX = 1, double scaleY = 1, PixelRect selection = default, bool preferAbove = false)
    {
        var control = new Rect(anchor.X, anchor.Y, target.Width * scaleX, target.Height * scaleY);
        var placed = PlaceAdjacent(control, ScreenRect(selection), ScreenRect(work),
            popup.Width * scaleX, popup.Height * scaleY, 0, preferAbove, alignRight: false);
        return new Point((placed.X - anchor.X) / scaleX, (placed.Y - anchor.Y) / scaleY);
    }

    private void CommitNumber(Point screenPoint)
    {
        var point = ToImage(screenPoint);
        var crop = session.Crop;
        double size = Math.Min(42, Math.Min(crop.Width, crop.Height));
        double x = Math.Clamp(point.X - size / 2, crop.X, crop.X + crop.Width - size);
        double y = Math.Clamp(point.Y - size / 2, crop.Y, crop.Y + crop.Height - size);
        AddGesture(new AnnotationObject
        {
            Kind = AnnotationKind.Number, Color = currentColor, Bounds = new(x, y, size, size),
            FontSize = currentFontSize, FontFamily = currentFontFamily, Number = session.Document.NextNumber()
        });
    }
}
