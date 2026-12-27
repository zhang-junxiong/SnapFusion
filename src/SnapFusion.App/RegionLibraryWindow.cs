using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using SnapFusion.App.Services;

namespace SnapFusion.App;

internal enum RegionLibraryAction { Recapture, CaptureBefore, CompareAfter, ForgetBefore, History, SelectNew }

internal sealed class RegionLibraryWindow : Window
{
    private sealed record Entry(string Label, LastCaptureRegion Region, string? Name = null);
    private readonly ListBox entries = new() { MinHeight = 108, MaxHeight = 240, DisplayMemberPath = nameof(Entry.Label) };
    private readonly TextBox name = new() { MaxLength = 48, MinWidth = 128, Margin = new(0, 0, 8, 4) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 4) };
    private readonly IReadOnlyList<LastCaptureRegion> recent;
    private readonly RegionPresetStore store;
    private readonly LastCaptureRegion? baseline;
    private readonly bool allowSave;
    private IReadOnlyList<RegionPresetStore.Item> saved = [];
    private readonly Button save, remove, recapture, before, after;

    internal RegionLibraryAction Choice { get; private set; }
    internal LastCaptureRegion? Selection => (entries.SelectedItem as Entry)?.Region;

    internal RegionLibraryWindow(IReadOnlyList<LastCaptureRegion> recent, RegionPresetStore store,
        LastCaptureRegion? baseline, bool allowSave)
    {
        this.recent = recent; this.store = store; this.baseline = baseline; this.allowSave = allowSave;
        Title = "SnapFusion · 最近与常用选区"; Width = 580; SizeToContent = SizeToContent.Height;
        MinWidth = 430; MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 24);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var body = new StackPanel { Margin = new(18) };
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        body.Children.Add(new Label { Content = "选取要重截的位置（物理像素）", Target = entries });
        AutomationProperties.SetName(entries, "最近与常用选区");
        body.Children.Add(entries);

        var capture = new WrapPanel { Margin = new(0, 8, 0, 4) }; body.Children.Add(capture);
        recapture = Add(capture, "重截此位置", () => Choose(RegionLibraryAction.Recapture));
        recapture.Style = UiTheme.Style("PrimaryButton");
        UiTheme.SetButtonIcon(recapture, "retake");
        Add(capture, "重新框选…", () => Choose(RegionLibraryAction.SelectNew));
        Add(capture, "查看历史图片", () => Choose(RegionLibraryAction.History));

        body.Children.Add(new Label { Content = "将选中的位置保存为常用选区", Target = name });
        var presets = new WrapPanel(); body.Children.Add(presets); presets.Children.Add(name);
        save = Add(presets, "保存名称", SaveName);
        remove = Add(presets, "移除常用选区", RemoveName);
        remove.SetResourceReference(ForegroundProperty, "DangerBrush");

        var comparison = new WrapPanel { Margin = new(0, 8, 0, 0) }; body.Children.Add(comparison);
        before = Add(comparison, "拍摄前图 A", () => Choose(RegionLibraryAction.CaptureBefore));
        after = Add(comparison, "拍摄后图 B 并对比", () => Choose(RegionLibraryAction.CompareAfter));
        if (baseline is not null)
            Add(comparison, "清除前图", () => Choose(RegionLibraryAction.ForgetBefore));
        body.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 0),
            Text = baseline is null
                ? "前后对比：先拍前图 A，切换被测程序的状态，再回到这里拍后图 B。前图只在本次运行保留。"
                : $"前图 A 的位置：{Describe(baseline)}。选择同一位置即可拍后图并打开对比。" });
        body.Children.Add(status);
        entries.SelectionChanged += (_, _) => RefreshButtons();
        name.TextChanged += (_, _) => RefreshButtons();
        RefreshList(null);
    }

    private static string Describe(LastCaptureRegion region) =>
        $"({region.Area.X}, {region.Area.Y}) · {region.Area.Width} × {region.Area.Height}";
    private static Button Add(Panel parent, string label, Action action)
    {
        var button = new Button { Content = label, MinHeight = 32, Padding = new(9, 4, 9, 4), Margin = new(0, 0, 6, 4) };
        button.Click += (_, _) => action();
        parent.Children.Add(button);
        return button;
    }

    private void Choose(RegionLibraryAction choice)
    {
        Choice = choice;
        DialogResult = true;
    }

    private void RefreshList(string? restoreName)
    {
        bool loaded = TryDataAction(() => saved = store.Load());
        var items = recent.Select((r, index) => new Entry($"最近 {index + 1}　{Describe(r)}", r)).ToList();
        items.AddRange(saved.Select(s => new Entry($"常用 · {s.Name}　{Describe(s.ToRegion())}", s.ToRegion(), s.Name)));
        if (baseline is not null && items.All(i => i.Region != baseline))
            items.Insert(0, new Entry($"前图 A　{Describe(baseline)}", baseline));
        entries.ItemsSource = items;
        entries.SelectedItem = (restoreName is null ? null : items.FirstOrDefault(i =>
            string.Equals(i.Name, restoreName, StringComparison.OrdinalIgnoreCase))) ??
            items.FirstOrDefault(i => i.Region == baseline) ?? items.FirstOrDefault();
        if (loaded && items.Count == 0) status.Text = "先框选并复制、保存或贴图，回到这里即可命名或重截图。";
        if (loaded && !allowSave) status.Text = "当前只读，可使用已有的常用选区。";
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        var choice = entries.SelectedItem as Entry;
        recapture.IsEnabled = before.IsEnabled = choice is not null;
        after.IsEnabled = baseline is not null && choice?.Region == baseline;
        save.IsEnabled = allowSave && choice is not null && !string.IsNullOrWhiteSpace(name.Text);
        remove.IsEnabled = allowSave && choice?.Name is not null;
        name.IsEnabled = allowSave;
    }

    private void SaveName()
    {
        if (!allowSave || Selection is not { } region) return;
        string label = name.Text.Trim();
        bool replace = saved.Any(e => string.Equals(e.Name, label, StringComparison.OrdinalIgnoreCase));
        if (replace && MessageBox.Show(this, $"用所选位置替换“{label}”？", "替换常用选区",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!TryDataAction(() => store.Save(label, region, replace))) return;
        status.Text = "常用选区已保存。"; name.Clear(); RefreshList(label);
    }

    private void RemoveName()
    {
        if (!allowSave || entries.SelectedItem is not Entry { Name: { } label }) return;
        if (MessageBox.Show(this, $"移除常用选区“{label}”？", "移除常用选区", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!TryDataAction(() => store.Remove(label))) return;
        status.Text = "常用选区已移除。"; RefreshList(null);
    }

    private bool TryDataAction(Action action)
    {
        try { action(); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            InvalidOperationException or ArgumentException or JsonException)
        { status.Text = error is ArgumentException or InvalidOperationException ? error.Message : "未能读取或写入常用选区。原文件已保留。"; return false; }
    }
}
