using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.History;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed partial class HistoryWindowTests
{
    [Fact]
    public Task ImportedTallPngIndexesTheBottomOfTheImage() => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0,0,400,17000));
            dc.DrawText(new FormattedText("ERROR 4820", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Consolas"), 36, Brushes.Black, 1), new Point(12,16830));
        }
        var image = new RenderTargetBitmap(400,17000,96,96,PixelFormats.Pbgra32);
        image.Render(visual); image.Freeze();
        await service.ConfigureAsync(true, 256L * 1024 * 1024, true);
        var id = Guid.NewGuid();
        Assert.True(service.TryEnqueue(id,image,"file"));
        await service.DrainAsync();
        await service.WaitForOcrAsync().WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        var found = await service.ReadAsync(r => r.List(10,0,false,"4820",false,true));
        Assert.Equal(id,Assert.Single(found).Id);
        Assert.Equal(HistoryTextState.Indexed,await service.ReadAsync(r => r.GetTextState(id)));
    });

    [Fact]
    public async Task ForegroundOwnsTheNextSlotWhenItInterruptsBackgroundOcr()
    {
        using var background = new CancellationTokenSource();
        Assert.True(WorkerClient.TryEnterBackground(background));
        bool held = true, foregroundHeld = false;
        try
        {
            var foreground = WorkerClient.TryEnterForegroundAsync(TestContext.Current.CancellationToken);
            Assert.True(background.IsCancellationRequested);
            Assert.False(await WorkerClient.TryEnterForegroundAsync(TestContext.Current.CancellationToken));
            Assert.False(WorkerClient.TryEnterBackground(background));
            WorkerClient.ReleaseBackground();
            held = false;
            foregroundHeld = await foreground.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(foregroundHeld);
            Assert.False(WorkerClient.TryEnterBackground(background));
        }
        finally
        {
            if (held) WorkerClient.ReleaseBackground();
            if (foregroundHeld) WorkerClient.Gate.Release();
        }
    }

    [Fact]
    public Task RealLocalOcrLetsHistoryFindAnErrorCodeFromASavedImage() => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, 520, 104));
            var text = new FormattedText("BIOS ERROR 4820", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Consolas"), 42, Brushes.Black, 1);
            drawing.DrawText(text, new Point(16, 18));
        }
        var image = new RenderTargetBitmap(520, 104, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();

        await service.ConfigureAsync(true, 256L * 1024 * 1024, indexText: true);
        var id = Guid.NewGuid();
        Assert.True(service.TryEnqueue(id, image, "capture"));
        await service.DrainAsync();
        await service.WaitForOcrAsync().WaitAsync(TimeSpan.FromSeconds(40), TestContext.Current.CancellationToken);
        var matching = await service.ReadAsync(store => store.List(50, 0, false, "4820", false, true));
        Assert.Equal(id, Assert.Single(matching).Id);
    });

    [Fact]
    public Task OcrBackfillsOnlyTheSavedCompositionAndStopsOnPolicyChange() => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0, firstWidth = 0;
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { })
        {
            RecognizeForHistory = async (image, token) =>
            {
                int attempt = Interlocked.Increment(ref calls);
                if (attempt <= 3) throw new WorkerYieldException();
                if (attempt == 4)
                {
                    firstWidth = image.PixelWidth;
                    return [new RecognitionItem("DUT-4820", null)];
                }
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
                return [];
            }
        };
        const long capacity = 256L * 1024 * 1024;
        await service.ConfigureAsync(true, capacity);
        var old = await service.ReadAsync(store => store.Save(ImageTransfer.EncodePng(Fixture(3, 2)),
            editableData: new EditableHistoryData(ImageTransfer.EncodePng(Fixture(9, 2)), "{}")));
        Assert.Equal(0, calls);
        await service.ConfigureAsync(true, capacity, indexText: true);
        await service.WaitForOcrAsync().WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(4, calls);
        Assert.Equal(3, firstWidth);
        Assert.Equal(old.Id, Assert.Single(await service.ReadAsync(store =>
            store.List(50, 0, false, "dut-4820", false, true))).Id);

        var id = Guid.NewGuid();
        Assert.True(service.TryEnqueue(id, Fixture(2, 2), "capture"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await service.ConfigureAsync(false, capacity, indexText: true);
        Assert.False(service.TextSearchEnabled);
        Assert.Contains(await service.ReadAsync(store => store.PendingOcr()), item => item.Id == id);
        await service.ClearTextIndexAsync();
        Assert.Empty(await service.ReadAsync(store => store.List(50, 0, false, "DUT-4820", false, true)));
    });
}
