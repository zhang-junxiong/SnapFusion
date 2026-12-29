using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Pin.Windows;

public sealed class PinManager : IDisposable
{
    public const long MaximumSurfacePixelsPerWindow = 16_000_000;
    public const long DefaultMaximumTotalSurfacePixels = 64_000_000;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly List<PinWindow> windows = [];
    private readonly Action<BitmapSource>? copy;
    private readonly Action<BitmapSource>? save;
    private readonly Action<PinWindow>? edit;
    private readonly Func<BitmapSource, CancellationToken, Task<IReadOnlyList<PinTextLine>>>? selectText;
    private readonly int maxCount;
    private readonly long maxPixels;
    private readonly long maxSurfacePixels;
    private readonly Dictionary<Guid, long> surfaces = [];
    private long pixels;
    private long surfacePixels;
    private bool disposed;

    public int Count => windows.Count;
    public long SurfacePixels => surfacePixels;
    public IReadOnlyList<PinWindow> Windows => windows.AsReadOnly();
    public IReadOnlyList<PinSnapshot> Snapshots => windows.Select(x => x.GetSnapshot()).ToArray();

    public PinManager(Action<BitmapSource>? copy = null, Action<BitmapSource>? save = null,
        int maxCount = 50, long maxPixels = 64_000_000, long maxSurfacePixels = DefaultMaximumTotalSurfacePixels,
        Func<BitmapSource, CancellationToken, Task<IReadOnlyList<PinTextLine>>>? selectText = null, Action<PinWindow>? edit = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPixels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSurfacePixels);
        this.copy = copy; this.save = save; this.edit = edit; this.selectText = selectText; this.maxCount = maxCount; this.maxPixels = maxPixels;
        this.maxSurfacePixels = Math.Min(maxSurfacePixels, DefaultMaximumTotalSurfacePixels);
    }

    public PinWindow Create(BitmapSource image, PixelPoint? origin = null, string? originalText = null)
    {
        dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(image);
        long cost = checked((long)image.PixelWidth * image.PixelHeight);
        if (cost <= 0 || windows.Count >= maxCount || cost > maxPixels - pixels)
            throw new InvalidOperationException("贴图已达到数量或像素内存上限，请先关闭部分贴图。");
        BitmapSource frozen = image.IsFrozen ? image : image.Clone();
        if (!frozen.IsFrozen) frozen.Freeze();
        var window = new PinWindow(frozen, origin, copy, save, ReserveSurface, selectText, edit, originalText);
        windows.Add(window); pixels += cost;
        window.Closed += (_, _) =>
        {
            if (windows.Remove(window)) pixels -= window.SourcePixels;
            ReleaseSurface(window.Id);
        };
        try { window.ShowPin(); return window; }
        catch
        {
            try { window.Close(); }
            finally { if (windows.Remove(window)) pixels -= window.SourcePixels; ReleaseSurface(window.Id); }
            throw;
        }
    }

    public void ReplaceImage(PinWindow pin, BitmapSource expected, BitmapSource image)
    {
        dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(image);
        if (!windows.Contains(pin) || !ReferenceEquals(pin.GetImage(), expected))
            throw new InvalidOperationException("原贴图已关闭或内容发生变化，请另贴一张。");
        long before = pin.SourcePixels;
        long cost = checked((long)image.PixelWidth * image.PixelHeight);
        if (cost <= 0 || cost > maxPixels - (pixels - before))
            throw new InvalidOperationException("更新后的图片超过贴图内存上限，请先裁剪图片。");
        var frozen = image.IsFrozen ? image : image.Clone();
        if (!frozen.IsFrozen) frozen.Freeze();
        pin.ReplaceImage(frozen);
        pixels += cost - before;
    }

    private void ReserveSurface(Guid id, long requestedPixels)
    {
        long previous = surfaces.GetValueOrDefault(id);
        if (requestedPixels <= 0 || requestedPixels > MaximumSurfacePixelsPerWindow ||
            requestedPixels > maxSurfacePixels - (surfacePixels - previous))
            throw new InvalidOperationException("贴图显示面积已达上限：每张最多 1600 万像素，全部贴图最多 6400 万像素。请缩小或关闭部分贴图。");
        surfaces[id] = requestedPixels;
        surfacePixels += requestedPixels - previous;
    }

    private void ReleaseSurface(Guid id)
    {
        if (surfaces.Remove(id, out long previous)) surfacePixels -= previous;
    }

    public void CloseAll() { dispatcher.VerifyAccess(); foreach (var window in windows.ToArray()) window.Close(); }
    private PinWindow[] Resolve(IEnumerable<Guid> identifiers)
    {
        dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(identifiers);
        var selected = identifiers.ToHashSet();
        var result = windows.Where(window => selected.Contains(window.Id)).ToArray();
        if (result.Length != selected.Count) throw new InvalidOperationException("所选贴图已关闭，请刷新列表后重试。");
        return result;
    }
    public void AssignGroup(IEnumerable<Guid> identifiers, string name)
    {
        string normalized = PinNames.Normalize(name);
        foreach (var pin in Resolve(identifiers)) pin.SetGroup(normalized);
    }
    public void SetLocked(IEnumerable<Guid> identifiers, bool value) { foreach (var pin in Resolve(identifiers)) pin.SetLocked(value); }
    public void SetVisible(IEnumerable<Guid> identifiers, bool value) { foreach (var pin in Resolve(identifiers)) pin.SetVisible(value); }
    public void CloseSelected(IEnumerable<Guid> identifiers) { foreach (var pin in Resolve(identifiers)) pin.Close(); }
    public PinLayoutPreset CaptureLayout(IEnumerable<Guid> identifiers, string name)
    {
        var preset = new PinLayoutPreset(PinNames.Normalize(name, false), Array.AsReadOnly(Resolve(identifiers).Select(pin => PinLayoutSlot.From(pin.GetSnapshot())).ToArray()));
        preset.Validate(); return preset;
    }
    public void ApplyLayout(IEnumerable<Guid> identifiers, PinLayoutPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset); preset.Validate();
        var selected = Resolve(identifiers);
        if (selected.Length != preset.Slots.Count) throw new InvalidOperationException("所选贴图数量必须与预设一致，布局未更改。");
        var slots = preset.Slots.ToArray();
        long finalPixels = surfacePixels;
        for (int i = 0; i < selected.Length; i++)
        {
            var target = selected[i].PlanLayoutBounds(slots[i]);
            long cost = (long)target.Width * target.Height;
            if (cost > MaximumSurfacePixelsPerWindow) throw new InvalidOperationException("布局超过单张贴图显示面积上限，布局未更改。");
            finalPixels = checked(finalPixels - surfaces.GetValueOrDefault(selected[i].Id) + cost);
        }
        if (finalPixels > maxSurfacePixels) throw new InvalidOperationException("布局超过全部贴图显示面积上限，布局未更改。");
        var previous = selected.Select(pin => PinLayoutSlot.From(pin.GetSnapshot())).ToArray();
        try { Apply(slots); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            try { Apply(previous); }
            catch (Exception rollback) when (rollback is not OutOfMemoryException)
            { throw new AggregateException("布局未完成且部分位置未能恢复；图片仍保留，可从贴图管理重新调整。", error, rollback); }
            throw new InvalidOperationException("布局未完成，原布局已恢复，图片仍保留。", error);
        }
        void Apply(PinLayoutSlot[] target)
        {
            // Release excess surface capacity before expanding another window in the same batch.
            for (int i = 0; i < selected.Length; i++)
                if (target[i].Zoom < selected[i].Zoom) selected[i].ApplyLayoutGeometry(target[i]);
            for (int i = 0; i < selected.Length; i++)
            {
                var pin = selected[i]; var state = target[i];
                pin.ApplyLayoutGeometry(state); pin.SetOpacity(state.Opacity); pin.Topmost = state.Topmost;
                pin.SetVisible(state.Visible); pin.SetLocked(state.Locked);
            }
        }
    }
    public void ExitAllPassThrough()
    {
        dispatcher.VerifyAccess();
        List<Exception>? errors = null;
        foreach (var window in windows.ToArray())
        {
            try { window.SetPassThrough(false); }
            catch (Exception error) when (error is not OutOfMemoryException) { (errors ??= []).Add(error); }
        }
        if (errors is not null) throw new AggregateException("部分贴图未能退出鼠标穿透，其余贴图已恢复。", errors);
    }
    public void ToggleVisibility()
    {
        dispatcher.VerifyAccess();
        bool hide = windows.Any(x => x.IsVisible);
        foreach (var window in windows) { if (hide) window.Hide(); else window.ShowPin(); }
    }
    public void ToggleTopmost()
    {
        dispatcher.VerifyAccess();
        bool topmost = !windows.All(x => x.Topmost);
        foreach (var window in windows) window.Topmost = topmost;
    }
    public void Dispose() { if (disposed) return; dispatcher.VerifyAccess(); CloseAll(); disposed = true; }
}

public sealed record PinSnapshot(Guid Id, PixelRect Bounds, double Zoom, double Opacity,
    bool Topmost, bool PassThrough, bool Visible, int Rotation, bool Mirrored, int SourceWidth, int SourceHeight)
{
    public string GroupName { get; init; } = "";
    public bool Locked { get; init; }
    public long ContentRevision { get; init; }
}
