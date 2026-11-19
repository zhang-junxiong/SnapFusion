using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App.Diagnostics;

/// <summary>Exercises real controls against owned pins and a fresh local fixture directory.</summary>
public static class PinManagementProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("PIN_MANAGEMENT_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        var checks = new Dictionary<string, bool>(); string? failure = null; string stage = "startup";
        using var pins = new PinManager();
        var store = new PinLayoutStore(Path.Combine(directory, "layouts.json"));
        var window = new PinManagementWindow(pins, store); PinManagementWindow? reopened = null;
        try
        {
            window.Show(); await Idle();
            var grid = Descendants<DataGrid>(window).Single();
            Check("empty-actions-disabled", !FindButton("锁定").IsEnabled && grid.Items.Count == 0);
            Check("read-does-not-persist", !File.Exists(Path.Combine(directory, "layouts.json")));
            var a = pins.Create(Fixture(Brushes.CadetBlue), new(80, 80));
            var b = pins.Create(Fixture(Brushes.Coral), new(300, 80));
            var c = pins.Create(Fixture(Brushes.DarkSeaGreen), new(520, 80));
            foreach (var pin in pins.Windows) pin.Topmost = false;
            window.Refresh(); await Idle();
            Select(0, 2); Check("multi-selection", grid.SelectedItems.Count == 2);
            SetText("分组名称", " 工作 "); Click("设置分组");
            Check("group-only-selection", a.GroupName == "工作" && c.GroupName == "工作" && b.GroupName == "");
            Check("selection-survives-refresh", grid.SelectedItems.Count == 2);
            Click("锁定"); Check("lock-only-selection", a.IsLocked && c.IsLocked && !b.IsLocked);
            Click("隐藏"); Check("hide-only-selection", !a.IsVisible && !c.IsVisible && b.IsVisible);
            Click("显示"); Click("解锁"); Check("recover-visible-unlocked", a.IsVisible && c.IsVisible && !a.IsLocked && !c.IsLocked);
            var filter = Named<ComboBox>("筛选分组"); filter.SelectedIndex = 2; await Idle();
            Check("group-filter", grid.Items.Count == 2);
            grid.SelectAll(); a.SetZoom(1.3); c.SetOpacity(.5); c.SetLocked(true); window.Refresh();
            SetText("布局名称", "参考布局"); Click("保存所选布局…");
            Check("save-real-metadata", store.Load().Count == 1 && store.Load()[0].Slots.Count == 2);
            a.SetZoom(.6); c.SetOpacity(1); c.SetLocked(false); Click("应用布局");
            Check("apply-real-layout", a.Zoom == 1.3 && c.Opacity == .5 && c.IsLocked);
            byte[] original = File.ReadAllBytes(Path.Combine(directory, "layouts.json"));
            int confirmations = 0; window.ConfirmOperation = _ => { confirmations++; return false; };
            Click("保存所选布局…"); Check("overwrite-cancel-preserves-file", confirmations == 1 && original.SequenceEqual(File.ReadAllBytes(Path.Combine(directory, "layouts.json"))));
            Click("关闭所选…"); Check("close-cancel-preserves-pins", confirmations == 2 && pins.Count == 3);
            window.Width = 800; window.Height = 560; await Idle();
            SaveWindow(window, Path.Combine(directory, "management-minimum.png"));
            Check("minimum-window-renders", window.ActualWidth >= 800 && FindButton("应用布局").IsVisible && grid.ActualHeight > 100);
            window.ConfirmOperation = _ => true; Click("关闭所选…");
            Check("close-only-selected", pins.Count == 1 && pins.Windows[0].Id == b.Id);
            window.Close();
            reopened = new PinManagementWindow(pins, new PinLayoutStore(Path.Combine(directory, "layouts.json"))); reopened.Show(); await Idle();
            var saved = Descendants<ComboBox>(reopened).Single(control => System.Windows.Automation.AutomationProperties.GetName(control) == "已存布局");
            Check("preset-reloads-after-reopen", saved.Items.Count == 1);
            reopened.ConfirmOperation = _ => true;
            Descendants<Button>(reopened).Single(button => Equals(button.Content, "删除布局…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check("delete-preset-keeps-pin", store.Load().Count == 0 && pins.Count == 1);
            reopened.Close(); reopened = null;
            File.WriteAllText(Path.Combine(directory, "layouts.json"), "{broken");
            reopened = new PinManagementWindow(pins, store); reopened.Show(); await Idle();
            var invalidGrid = Descendants<DataGrid>(reopened).Single(); invalidGrid.SelectAll();
            var buttons = Descendants<Button>(reopened).ToArray();
            Check("bad-file-disables-only-layout", !buttons.Single(button => Equals(button.Content, "保存所选布局…")).IsEnabled && buttons.Single(button => Equals(button.Content, "锁定")).IsEnabled && File.ReadAllText(Path.Combine(directory, "layouts.json")) == "{broken");
            stage = "complete";
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error.GetType().Name + ":" + stage; }
        finally { reopened?.Close(); window.Close(); pins.CloseAll(); }
        Check("all-pin-surfaces-released", pins.Count == 0 && pins.SurfacePixels == 0);
        File.WriteAllText(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new { checks, failure, stage, ownFixturesOnly = true, globalInput = false, clipboardAccess = false }, new JsonSerializerOptions { WriteIndented = true }));
        return failure is null && checks.Values.All(value => value) ? 0 : 1;

        void Check(string name, bool value) { stage = name; checks[name] = value; }
        Button FindButton(string text) => Descendants<Button>(window).Single(button => Equals(button.Content, text));
        void Click(string text) { stage = text; var button = FindButton(text); if (!button.IsEnabled) throw new InvalidOperationException("Disabled owned control"); button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        T Named<T>(string name) where T : FrameworkElement => Descendants<T>(window).Single(control => System.Windows.Automation.AutomationProperties.GetName(control) == name);
        void SetText(string name, string value) => Named<TextBox>(name).Text = value;
        void Select(params int[] indices) { var grid = Descendants<DataGrid>(window).Single(); grid.SelectedItems.Clear(); foreach (int index in indices) grid.SelectedItems.Add(grid.Items[index]); }
    }
    private static async Task Idle() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); if (child is T value) yield return value;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
    private static BitmapSource Fixture(Brush brush)
    {
        var visual = new DrawingVisual(); using (var draw = visual.RenderOpen())
        { draw.DrawRectangle(brush, null, new Rect(0, 0, 160, 100)); draw.DrawEllipse(Brushes.White, null, new Point(80, 50), 25, 25); }
        var image = new RenderTargetBitmap(160, 100, 96, 96, PixelFormats.Pbgra32); image.Render(visual); image.Freeze(); return image;
    }
    private static void SaveWindow(Window window, string path)
    {
        var image = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32); image.Render(window);
        using var file = File.Create(path); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); encoder.Save(file);
    }
}
