using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

public sealed class PinManagementTests : IDisposable
{
    [Fact]
    public Task ManagementRefreshDoesNotResetUnchangedRowsOrLoseMultiSelection() => Sta(async () =>
    {
        using var pins = new PinManager();
        var first = pins.Create(Fixture()); var second = pins.Create(Fixture());
        var page = new SnapFusion.App.PinManagementView(pins, new PinLayoutStore(LayoutPath));
        try
        {
            var table = (System.Windows.Controls.DataGrid)page.GetType()
                .GetField("table", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(page)!;
            table.SelectAll();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            int resets = 0;
            ((System.Collections.Specialized.INotifyCollectionChanged)table.Items).CollectionChanged += (_, e) =>
            { if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++; };
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (int i=0; i<30; i++) page.Refresh();
            TestContext.Current.TestOutputHelper!.WriteLine($"30 unchanged refreshes: {resets} resets, {timer.Elapsed.TotalMilliseconds:F2}ms.");
            Assert.Equal(0, resets);
            first.SetLocked(true); second.SetLocked(true); page.Refresh();
            Assert.Equal(0, resets); Assert.Equal(2, table.SelectedItems.Count);
            first.SetGroup("docs"); page.Refresh();
            Assert.Equal(2, table.SelectedItems.Count);
            second.Close(); page.Refresh();
            Assert.Single(table.Items.Cast<object>());
        }
        finally { page.Close(); }
    });

    private readonly string directory = Path.Combine(Path.GetTempPath(), "SnapFusionPinManagementTests", Guid.NewGuid().ToString("N"));
    private string LayoutPath => Path.Combine(directory, "layouts.json");
    private static PinLayoutPreset Layout(string name = "工作") => new(name, [new(100, 100, 1, .7, false, true, true)]);

    [Fact]
    public async Task LockProtectsGeometryButAllowsRecoveryOpacityVisibilityAndClose() => await Sta(async () =>
    {
        using var pins = new PinManager(); var pin = pins.Create(Fixture()); pin.SetLocked(true);
        var before = pin.GetSnapshot(); var image = pin.GetImage();
        Assert.Throws<InvalidOperationException>(() => pin.SetZoom(2));
        Assert.Throws<InvalidOperationException>(() => pin.MoveTo(new(300, 300)));
        Assert.Throws<InvalidOperationException>(pin.Rotate90); Assert.Throws<InvalidOperationException>(pin.Mirror);
        Assert.Equal(before, pin.GetSnapshot()); Assert.Same(image, pin.GetImage());
        pin.SetOpacity(.5); pin.SetPassThrough(true); pins.ExitAllPassThrough();
        pins.SetVisible([pin.Id], false); Assert.False(pin.IsVisible);
        pins.SetVisible([pin.Id], true); Assert.True(pin.IsVisible); Assert.False(pin.IsPassThrough);
        pin.SetLocked(false); pin.SetZoom(2); Assert.Equal(2, pin.Zoom);
        pin.SetLocked(true); pins.CloseSelected([pin.Id]); Assert.Equal(0, pins.Count); Assert.Equal(0, pins.SurfacePixels);
        await Task.CompletedTask;
    });

    [Fact]
    public async Task BatchResolvesAllIdsBeforeChangingOnlyTheSelection() => await Sta(async () =>
    {
        using var pins = new PinManager(); var a = pins.Create(Fixture()); var b = pins.Create(Fixture()); var c = pins.Create(Fixture());
        Assert.Throws<InvalidOperationException>(() => pins.AssignGroup([a.Id, Guid.NewGuid()], "坏的"));
        Assert.Equal("", a.GroupName);
        pins.AssignGroup([a.Id, a.Id, c.Id], "  开发  "); Assert.Equal("开发", a.GroupName); Assert.Equal("开发", c.GroupName); Assert.Equal("", b.GroupName);
        pins.SetLocked([a.Id, c.Id], true); pins.SetVisible([a.Id, c.Id], false);
        Assert.True(b.IsVisible); Assert.False(b.IsLocked);
        pins.CloseSelected([a.Id, c.Id]); Assert.Same(b, Assert.Single(pins.Windows));
        await Task.CompletedTask;
    });

    [Fact]
    public async Task LayoutRoundTripsInCreationOrderWithoutChangingImagesGroupsOrPassThrough() => await Sta(async () =>
    {
        using var pins = new PinManager(); var a = pins.Create(Fixture(), new(150, 150)); var b = pins.Create(Fixture(), new(300, 200));
        a.SetZoom(2); a.SetOpacity(.4); a.Topmost = false; a.SetGroup("甲"); a.SetPassThrough(true); a.SetLocked(true);
        b.SetVisible(false); b.SetGroup("乙"); var image = a.GetImage();
        var preset = pins.CaptureLayout([b.Id, a.Id], " 工作 "); var states = pins.Snapshots.ToArray();
        a.SetLocked(false); a.MoveTo(new(400, 400)); a.SetZoom(.5); a.SetOpacity(1); b.SetVisible(true);
        pins.ApplyLayout([b.Id, a.Id], preset);
        Assert.Equal(states, pins.Snapshots); Assert.Same(image, a.GetImage()); Assert.True(a.IsPassThrough);
        await Task.CompletedTask;
    });

    [Fact]
    public async Task FinalBudgetAllowsSwapByShrinkingBeforeExpansionAndRejectsOverflowAtomically() => await Sta(async () =>
    {
        using var pins = new PinManager(maxSurfacePixels: 50_000);
        var a = pins.Create(Fixture()); var b = pins.Create(Fixture()); b.SetZoom(2);
        pins.ApplyLayout([a.Id, b.Id], new("交换", [new(100, 100, 2, 1, false, true, false), new(300, 100, 1, 1, false, true, false)]));
        Assert.Equal(50_000, pins.SurfacePixels); Assert.Equal(2, a.Zoom); Assert.Equal(1, b.Zoom);
        var before = pins.Snapshots.ToArray();
        Assert.Throws<InvalidOperationException>(() => pins.ApplyLayout([a.Id, b.Id], new("超限", [new(100, 100, 2, 1, false, true, false), new(300, 100, 2, 1, false, true, false)])));
        Assert.Equal(before, pins.Snapshots);
        Assert.Throws<InvalidOperationException>(() => pins.ApplyLayout([a.Id, b.Id], Layout())); Assert.Equal(before, pins.Snapshots);
        Assert.Throws<ArgumentException>(() => pins.ApplyLayout([a.Id], Layout() with { Slots = [new(1, 1, double.NaN, 1, false, true, false)] })); Assert.Equal(before, pins.Snapshots);
        await Task.CompletedTask;
    });

    [Fact]
    public async Task OffscreenLockedLayoutRemainsReachable() => await Sta(async () =>
    {
        using var pins = new PinManager(); var pin = pins.Create(Fixture());
        pins.ApplyLayout([pin.Id], new("离屏", [new(-999999, -999999, 1, 1, false, true, true)]));
        Assert.Contains(new SnapFusion.Capture.Windows.DisplayGeometryService().GetDisplays(), display => display.WorkingArea.Contains(pin.PhysicalBounds));
        Assert.True(pin.IsLocked); await Task.CompletedTask;
    });

    [Fact]
    public void StoreRoundTripsMetadataAndRequiresExplicitOverwrite()
    {
        var store = new PinLayoutStore(LayoutPath); Assert.Empty(store.Load()); Assert.False(Directory.Exists(directory));
        store.Save(Layout()); Assert.Equal(Layout().Slots, Assert.Single(new PinLayoutStore(LayoutPath).Load()).Slots);
        var before = File.ReadAllBytes(LayoutPath); Assert.Throws<InvalidOperationException>(() => store.Save(Layout())); Assert.Equal(before, File.ReadAllBytes(LayoutPath));
        store.Save(Layout() with { Slots = [new(200, 100, 2, 1, true, false, false)] }, overwrite: true);
        Assert.Equal(200, Assert.Single(store.Load()).Slots[0].X);
        Assert.Equal(new[] { "SchemaVersion", "Presets" }, JsonNode.Parse(File.ReadAllText(LayoutPath))!.AsObject().Select(p => p.Key));
        Assert.DoesNotContain("Image", File.ReadAllText(LayoutPath), StringComparison.OrdinalIgnoreCase);
        Assert.Single(Directory.GetFiles(directory)); store.Delete("工作"); Assert.Empty(store.Load());
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{\"SchemaVersion\":99,\"Presets\":[]}")]
    [InlineData("{\"SchemaVersion\":1,\"Presets\":[null]}")]
    public void InvalidFilesAreNeverReplacedBySaveOrDelete(string content)
    {
        Directory.CreateDirectory(directory); File.WriteAllText(LayoutPath, content); var store = new PinLayoutStore(LayoutPath);
        Assert.NotNull(Record.Exception(() => store.Load())); Assert.NotNull(Record.Exception(() => store.Save(Layout())));
        Assert.NotNull(Record.Exception(() => store.Delete("工作"))); Assert.Equal(content, File.ReadAllText(LayoutPath)); Assert.Single(Directory.GetFiles(directory));
    }

    [Fact]
    public void StoreRejectsLimitsAndLockedFileWithoutLosingPreviousData()
    {
        var store = new PinLayoutStore(LayoutPath); for (int i = 0; i < 20; i++) store.Save(Layout($"布局{i}"));
        var before = File.ReadAllBytes(LayoutPath); Assert.Throws<InvalidOperationException>(() => store.Save(Layout("额外")));
        Assert.Throws<ArgumentException>(() => store.Save(Layout() with { Slots = Enumerable.Repeat(Layout().Slots[0], 51).ToArray() }));
        using (var locked = new FileStream(LayoutPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.Throws<IOException>(() => store.Save(Layout("布局0"), true));
        Assert.Equal(before, File.ReadAllBytes(LayoutPath)); Assert.Single(Directory.GetFiles(directory));
        File.WriteAllBytes(LayoutPath, new byte[128 * 1024 + 1]); Assert.Throws<InvalidDataException>(() => store.Load());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SessionReadsLegacyAndCurrentMetadata(int schema) => await Sta(async () =>
    {
        using var pins = new PinManager(); var pin = pins.Create(Fixture()); pin.SetGroup("资料"); pin.SetLocked(true);
        var service = new PinSessionService(Path.Combine(directory, "pins"), new SafeDiagnosticsLog(Path.Combine(directory, "logs")));
        await service.ConfigureAsync(true, false); await service.CheckpointAsync(pins, true);
        string path = Path.Combine(directory, "pins", "session.json"); var json = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal(2, (int)json["SchemaVersion"]!);
        if (schema == 1)
        {
            json["SchemaVersion"] = 1; foreach (var item in json["Pins"]!.AsArray()) { item!.AsObject().Remove("GroupName"); item.AsObject().Remove("Locked"); }
            File.WriteAllText(path, json.ToJsonString());
        }
        pins.CloseAll(); var restored = PinSessionService.Restore(pins, Assert.Single(await service.LoadAsync()));
        Assert.Equal(schema == 1 ? "" : "资料", restored.GroupName); Assert.Equal(schema == 2, restored.IsLocked);
        await service.ConfigureAsync(false, false);
    });

    [Theory]
    [InlineData("bad\nname")]
    [InlineData("")]
    [InlineData("  ")]
    public void PresetsRejectInvalidNames(string name) => Assert.Throws<ArgumentException>(() => Layout(name).Validate());

    internal static BitmapSource Fixture()
    {
        byte[] pixels = new byte[100 * 100 * 4]; for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 180; pixels[i + 1] = (byte)(i / 400); pixels[i + 2] = 40; pixels[i + 3] = 255; }
        var image = BitmapSource.Create(100, 100, 96, 96, PixelFormats.Bgra32, null, pixels, 400); image.Freeze(); return image;
    }
    private static async Task Sta(Func<Task> action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint previous = SetThreadDpiAwarenessContext(new(-4)); Exception? failure = null;
            var dispatcher = Dispatcher.CurrentDispatcher; SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () => { try { await action(); } catch (Exception error) { failure = error; } finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); } }));
            Dispatcher.Run(); SetThreadDpiAwarenessContext(previous);
            if (failure is null) done.SetResult(); else done.SetException(failure);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); await done.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    public void Dispose()
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "SnapFusionPinManagementTests")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(directory).StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException();
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
}
