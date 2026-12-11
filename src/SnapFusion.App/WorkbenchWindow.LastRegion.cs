using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Compare;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App;

/// <summary>Physical geometry independent of enumeration order, taskbar and transient HWNDs.</summary>
internal sealed class CaptureDisplayLayout
{
    private readonly (string Name, PixelRect Bounds, bool Primary)[] displays;
    private string? key;

    private CaptureDisplayLayout(IReadOnlyList<DisplayInfo> current)
    {
        displays = current.Select(d => (Name: d.DeviceName, d.Bounds, Primary: d.IsPrimary))
            .OrderBy(d => d.Name, StringComparer.Ordinal).ThenBy(d => d.Bounds.X).ThenBy(d => d.Bounds.Y).ToArray();
        Bounds = PixelRect.FromEdges(displays.Min(d => d.Bounds.X), displays.Min(d => d.Bounds.Y),
            displays.Max(d => d.Bounds.Right), displays.Max(d => d.Bounds.Bottom));
    }

    internal PixelRect Bounds { get; }
    internal string Key => key ??= ComputeKey();
    internal static CaptureDisplayLayout From(IReadOnlyList<DisplayInfo> displays) => new(displays);
    internal bool Matches(CaptureDisplayLayout other) => displays.AsSpan().SequenceEqual(other.displays);

    private string ComputeKey()
    {
        // Length-prefixed UTF-8 strings and fixed-width integers form a locale-independent key.
        using var data = new MemoryStream();
        using (var writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true))
            foreach (var (name, area, primary) in displays)
            {
                writer.Write(name); writer.Write(area.X); writer.Write(area.Y);
                writer.Write(area.Width); writer.Write(area.Height); writer.Write(primary);
            }
        return Convert.ToHexString(SHA256.HashData(data.GetBuffer().AsSpan(0, checked((int)data.Length))));
    }
}

internal sealed record LastCaptureRegion(string DisplayKey, PixelRect Area)
{
    internal LastCaptureRegion(CaptureDisplayLayout layout, PixelRect area) : this(layout.Key, area) { }

    internal PixelRect? Resolve(CaptureDisplayLayout current, PixelRect frame) =>
        string.Equals(DisplayKey, current.Key, StringComparison.Ordinal) && frame.Contains(Area) ? Area : null;
}

internal sealed record RegionCaptureRequest(LastCaptureRegion Region, Action<BitmapSource>? Receive = null);

public sealed partial class WorkbenchWindow
{
    private LastCaptureRegion? lastCaptureRegion;
    private CaptureDisplayLayout? workbenchCaptureLayout;
    private readonly List<LastCaptureRegion> recentRegions = [];
    private (LastCaptureRegion Region, BitmapSource Image)? regionBaseline;
    private RegionLibraryWindow? activeRegionLibrary;
    private bool regionLibraryOpen => activeRegionLibrary is not null;
    private int regionEpoch;
    internal LastCaptureRegion? LastSuccessfulRegion => lastCaptureRegion;

    private void RememberSuccessfulCapture(PixelRect area, CaptureDisplayLayout? layout)
    {
        if (layout is null || area.IsEmpty || !layout.Bounds.Contains(area)) return;
        var region = new LastCaptureRegion(layout, area);
        lastCaptureRegion = region;
        if (settings.SensitiveMode) return;
        recentRegions.Remove(region);
        recentRegions.Insert(0, region);
        if (recentRegions.Count > 12) recentRegions.RemoveAt(12);
    }

    private void ClearRegionSession()
    {
        regionEpoch++;
        recentRegions.Clear();
        lastCaptureRegion = null;
        regionBaseline = null;
        if (activeRegionLibrary?.IsVisible == true) activeRegionLibrary.Close();
    }

    internal Task RepeatLastRegionAsync() => CaptureAsync(selectRegion: true, repeatLastRegion: true);

    private async Task OpenRegionLibraryAsync()
    {
        if (exiting || capturing || applyingSettings || regionLibraryOpen || trayCaptureChoice is not null) return;
        int epoch = regionEpoch;
        var store = new RegionPresetStore(Path.Combine(dataDirectory, "region-presets.json"));
        var dialog = new RegionLibraryWindow(recentRegions.ToArray(), store, regionBaseline?.Region,
            persistenceEnabled && !settingsStore.IsReadOnly && !settings.SensitiveMode);
        if (IsVisible) dialog.Owner = this;
        activeRegionLibrary = dialog;
        using var closeOnExit = lifetime.Token.Register(() => Dispatcher.InvokeAsync(() =>
        {
            if (dialog.IsVisible) dialog.Close();
        }));
        try { if (dialog.ShowDialog() != true) return; }
        finally { activeRegionLibrary = null; }
        if (exiting || applyingSettings || epoch != regionEpoch) return;
        switch (dialog.Choice)
        {
            case RegionLibraryAction.SelectNew:
                await CaptureAsync(selectRegion: true);
                return;
            case RegionLibraryAction.History:
                ShowWorkbench();
                NavigateTo(WorkbenchPage.History);
                return;
            case RegionLibraryAction.ForgetBefore:
                regionBaseline = null;
                status.Text = "已清除前图 A。";
                return;
        }
        if (dialog.Selection is not { } selected) return;
        if (dialog.Choice == RegionLibraryAction.Recapture)
        {
            await CaptureAsync(selectRegion: true, repeatLastRegion: true, regionRequest: new(selected));
            return;
        }
        var area = selected.Area;
        if (area.Width > 16384 || area.Height > 16384 || (long)area.Width * area.Height > ImageRegistration.MaximumInputPixels)
        {
            ShowWorkbench();
            status.Text = "所选区域超过图片对比上限，请框选较小的区域。";
            return;
        }
        bool isBefore = dialog.Choice == RegionLibraryAction.CaptureBefore;
        var prior = regionBaseline;
        if (!isBefore && (prior is null || prior.Value.Region != selected)) return;
        if (!isBefore && comparisonWindow is { } existing && MessageBox.Show(existing,
            "使用本次拍摄的 A、B 替换当前图片对比中的两张图？", "前后对比",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        BitmapSource? fresh = null;
        await CaptureAsync(selectRegion: true, repeatLastRegion: true,
            regionRequest: new(selected, bitmap => fresh = bitmap));
        if (exiting || epoch != regionEpoch) return;
        if (fresh is null) { ShowWorkbench(); return; }
        if (isBefore)
        {
            regionBaseline = (selected, fresh);
            status.Text = "已拍前图 A。切换被测程序状态后，在“最近与常用选区”中选择“拍摄后图 B 并对比”。";
            ShowWorkbench();
            return;
        }
        var comparison = comparisonWindow ?? CreateComparisonWindow(null);
        comparison.Show(); comparison.Activate();
        if (await comparison.LoadCapturedPairAsync(prior!.Value.Image, fresh) && epoch == regionEpoch)
            regionBaseline = null;
    }

    private ComparisonWindow CreateComparisonWindow(BitmapSource? initial)
    {
        var opened = new ComparisonWindow(initial, GetScreenshotAi());
        comparisonWindow = opened;
        opened.Closed += (_, _) =>
        {
            comparisonWindowCleanup = Task.WhenAll(comparisonWindowCleanup, opened.CleanupTask);
            if (ReferenceEquals(comparisonWindow, opened)) comparisonWindow = null;
        };
        return opened;
    }
}

internal sealed partial class ComparisonWindow
{
    internal async Task<bool> LoadCapturedPairAsync(BitmapSource before, BitmapSource after)
    {
        if (closed || busyCommand || exporting is not null) return false;
        bool loaded = false;
        await Run(async () =>
        {
            await SetImageAsync(true, before);
            if (closed) return;
            await SetImageAsync(false, after);
            if (closed) return;
            alignment.SelectedIndex = (int)ComparisonAlignment.Original;
            offsetX.Text = offsetY.Text = "0";
            if (mode.SelectedIndex == (int)ComparisonMode.SideBySide && before.PixelWidth > 8192)
                mode.SelectedIndex = (int)ComparisonMode.Overlay;
            loaded = true;
        });
        return loaded;
    }
}
