using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.History;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed partial class HistoryWindowTests
{
    [Fact]
    public Task PendingQueryPreventsBatchDeletionAndDraftsSurviveSelectionAndFavorite() => WithBatchHistory(3, async (window, service, ids) =>
    {
        var list = Field<ListBox>(window, "list");
        var tags = Field<TextBox>(window, "tags");
        var id = (Guid)((ListBoxItem)list.SelectedItem).Tag;
        tags.Text = "草稿 A";
        list.SelectedIndex = 1;
        Assert.NotEqual("草稿 A", tags.Text);
        list.SelectedIndex = 0;
        Assert.Equal("草稿 A", tags.Text);
        Field<Button>(window, "favoriteButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => !Field<bool>(window, "busy"));
        Assert.Equal("草稿 A", tags.Text);
        SetBatchCheck(BatchBoxes(window)[id], true);
        Field<TextBox>(window, "search").Text = "not-applied";
        Assert.False(Field<Button>(window, "deleteChecked").IsEnabled);
        bool asked = false;
        await window.View.DeleteCheckedAsync(_ => { asked = true; return true; });
        Assert.False(asked);
        Assert.NotNull(await service.ReadAsync(r => r.Get(id)));
    });

    [Fact]
    public Task BatchExportNeverOverwritesFilesAndTaggingRespectsDrafts() => WithBatchHistory(3, async (window, service, ids) =>
    {
        using var output = new TestDirectory();
        Directory.CreateDirectory(output.Path);
        var list = Field<ListBox>(window, "list");
        var draftId = (Guid)((ListBoxItem)list.SelectedItem).Tag;
        Field<TextBox>(window, "tags").Text = "unfinished";
        foreach (Guid id in ids) SetBatchCheck(BatchBoxes(window)[id], true);
        await window.View.ExportBatchAsync(output.Path);
        var files = Directory.GetFiles(output.Path, "*.png");
        Assert.Equal(3, files.Length);
        var original = await service.ReadAsync(r => r.ReadPng(ids[0], TestContext.Current.CancellationToken));
        Assert.All(files, file => Assert.Equal(original, File.ReadAllBytes(file)));
        File.WriteAllText(files[0], "unrelated file");
        await window.View.ExportBatchAsync(output.Path);
        Assert.Equal("unrelated file", File.ReadAllText(files[0]));
        Assert.Equal(3, Directory.GetFiles(output.Path).Length);
        await window.View.TagBatchAsync("group");
        foreach (var id in ids)
        {
            var stored = await service.ReadAsync(r => r.Get(id)!);
            Assert.Equal(draftId != id, stored.Tags.Contains("group"));
            if (id != ids[2]) Assert.Contains("batch-match", stored.Tags);
        }
        Assert.Equal("unfinished", Field<TextBox>(window, "tags").Text);
    });

    [Fact]
    public Task ExplicitRestoreReinstatesTheOriginalRecordWithoutRevivingOcr() => WithBatchHistory(2, async (_, service, ids) =>
    {
        await service.ReadAsync(r =>
        {
            var item = r.Get(ids[0])!;
            Assert.True(r.SaveOcr(item.Id, item.Sha256, "old-index"));
            Assert.True(r.RemoveFromHistory(item.Id));
            Assert.Single(r.List());
            Assert.True(r.RestoreToList(item.Id));
            Assert.Equal(2, r.List().Count);
            Assert.True(r.Get(item.Id)!.Favorite);
            Assert.Empty(r.List(10, 0, false, "old-index", false, true));
            Assert.True(r.DeletePermanently(item.Id));
            Assert.False(r.RestoreToList(item.Id));
            return true;
        });
    });

    [Fact]
    public Task TallDetailPreviewsBoundBothAxes() => OnSta(() =>
    {
        var png = ImageTransfer.EncodePng(Fixture(60, 6000));
        var preview = ImageTransfer.LoadPng(png, 720);
        Assert.Equal(720, preview.PixelHeight);
        Assert.InRange(preview.PixelWidth, 7, 8);
        Assert.Equal(6000, ImageTransfer.LoadPng(png).PixelHeight);
        var portrait = ImageTransfer.LoadPng(ImageTransfer.EncodePng(Fixture(360, 1000)), 720);
        Assert.Equal(360, portrait.PixelWidth);
        Assert.Equal(1000, portrait.PixelHeight);
        var large = ImageTransfer.LoadPng(ImageTransfer.EncodePng(Fixture(720, 1200)), 720);
        Assert.True((long)large.PixelWidth * large.PixelHeight <= 720 * 720);
        Assert.Equal(720, large.PixelHeight);
        return Task.CompletedTask;
    });

    [Fact]
    public Task PreviewSelectionDoesNotEnableBatchDeletion() => WithBatchHistory(3, async (window, service, ids) =>
    {
        Assert.NotNull(Field<ListBox>(window, "list").SelectedItem);
        Assert.Empty(BatchChecked(window));
        Assert.Equal("已勾选 0 条", Field<TextBlock>(window, "selectionSummary").Text);
        Assert.Contains("未勾选", Field<TextBlock>(window, "previewState").Text);
        Assert.False(Field<Button>(window, "deleteChecked").IsEnabled);
        Assert.All(BatchBoxes(window).Values, box => Assert.False(box.IsChecked));
        bool asked = false;
        await window.View.DeleteCheckedAsync(_ => { asked = true; return true; });
        Assert.False(asked);
        Assert.Equal(3, await service.ReadAsync(repository => repository.List(includeRemoved: true).Count));
    });

    [Fact]
    public Task SwitchingHistoryLayoutPreservesChecksPreviewAndUnsavedTags() => WithBatchHistory(5, async (window, _, ids) =>
    {
        var list = Field<ListBox>(window, "list");
        var selected = list.SelectedItem;
        var tags = Field<TextBox>(window, "tags");
        tags.Text = "尚未保存";
        SetBatchCheck(BatchBoxes(window)[ids[1]], true);
        BatchButton(window, "缩略图").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BatchLayoutIdle();
        Assert.False(Field<Image>(window, "preview").IsVisible);
        Assert.True(BatchBoxes(window)[ids[1]].IsChecked);
        SetBatchCheck(BatchBoxes(window)[ids[2]], true);
        BatchButton(window, "列表与预览").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BatchLayoutIdle();
        Assert.True(Field<Image>(window, "preview").IsVisible);
        Assert.Same(selected, list.SelectedItem);
        Assert.Equal("尚未保存", tags.Text);
        Assert.True(BatchChecked(window).Keys.ToHashSet().SetEquals([ids[1], ids[2]]));
    });

    [Fact]
    public Task BatchDeletionCancellationKeepsChecksAndConfirmationDeletesOnlyCheckedRecords() => WithBatchHistory(4, async (window, service, ids) =>
    {
        Guid[] selected = [ids[0], ids[1]];
        foreach (Guid id in selected) SetBatchCheck(BatchBoxes(window)[id], true);
        Assert.True(Field<Button>(window, "deleteChecked").IsEnabled);
        Assert.Contains("2", Field<TextBlock>(window, "selectionSummary").Text);
        int confirmations = 0;
        await window.View.DeleteCheckedAsync(entries =>
        {
            confirmations++;
            Assert.True(selected.ToHashSet().SetEquals(entries.Select(entry => entry.Id)));
            return false;
        });
        Assert.Equal(1, confirmations);
        Assert.True(selected.ToHashSet().SetEquals(BatchChecked(window).Keys));
        Assert.All(selected, id => Assert.True(BatchBoxes(window)[id].IsChecked));
        Assert.Equal(4, await service.ReadAsync(repository => repository.List(includeRemoved: true).Count));

        await window.View.DeleteCheckedAsync(entries =>
        {
            confirmations++;
            Assert.True(selected.ToHashSet().SetEquals(entries.Select(entry => entry.Id)));
            return true;
        });
        Assert.Equal(2, confirmations);
        var remaining = await service.ReadAsync(repository => repository.List(includeRemoved: true).Select(entry => entry.Id).ToHashSet());
        Assert.True(ids.Except(selected).ToHashSet().SetEquals(remaining));
        Assert.Equal(2, Field<ListBox>(window, "list").Items.Count);
        Assert.Empty(BatchChecked(window));
        Assert.False(Field<Button>(window, "deleteChecked").IsEnabled);
        Assert.Contains("2", Field<TextBlock>(window, "batchFeedback").Text);
    });

    [Fact]
    public Task SelectPageAffectsOnlyVisiblePageAndChecksSurvivePagingAndRefresh() => WithBatchHistory(51, async (window, _, _) =>
    {
        Guid[] firstPage = BatchBoxes(window).Keys.ToArray();
        Assert.Equal(50, firstPage.Length);
        SetBatchCheck(Field<CheckBox>(window, "selectPage"), true);
        Assert.True(firstPage.ToHashSet().SetEquals(BatchChecked(window).Keys));
        Assert.All(BatchBoxes(window).Values, box => Assert.True(box.IsChecked));

        Field<Button>(window, "next").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => Field<int>(window, "offset") == 50 && BatchBoxes(window).Count == 1 && !Field<bool>(window, "busy"));
        Assert.Equal(50, BatchChecked(window).Count);
        Assert.False(Field<CheckBox>(window, "selectPage").IsChecked);
        Guid last = BatchBoxes(window).Keys.Single();
        Assert.DoesNotContain(last, firstPage);
        SetBatchCheck(Field<CheckBox>(window, "selectPage"), true);
        Assert.Equal(51, BatchChecked(window).Count);
        SetBatchCheck(Field<CheckBox>(window, "selectPage"), false);
        Assert.True(firstPage.ToHashSet().SetEquals(BatchChecked(window).Keys));
        Assert.False(BatchBoxes(window)[last].IsChecked);

        Field<Button>(window, "previous").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => Field<int>(window, "offset") == 0 && BatchBoxes(window).Count == 50 && !Field<bool>(window, "busy"));
        Assert.True(Field<CheckBox>(window, "selectPage").IsChecked);
        await window.View.RefreshPageAsync();
        Assert.True(firstPage.ToHashSet().SetEquals(BatchChecked(window).Keys));
        Assert.All(BatchBoxes(window).Values, box => Assert.True(box.IsChecked));
        SetBatchCheck(Field<CheckBox>(window, "selectPage"), false);
        Assert.Empty(BatchChecked(window));
        Assert.False(Field<Button>(window, "deleteChecked").IsEnabled);
    });

    [Theory]
    [InlineData("search", 2)]
    [InlineData("favorites", 2)]
    [InlineData("removed", 4)]
    public Task ActualFilterChangesClearBatchChecks(string filter, int expectedRows) => WithBatchHistory(4, async (window, _, _) =>
    {
        Guid selected = BatchBoxes(window).Keys.First();
        SetBatchCheck(BatchBoxes(window)[selected], true);
        await window.View.RefreshPageAsync();
        Assert.Contains(selected, BatchChecked(window).Keys);
        BatchButton(window, "搜索").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => !Field<bool>(window, "busy"));
        Assert.Contains(selected, BatchChecked(window).Keys);

        switch (filter)
        {
            case "search":
                Field<TextBox>(window, "search").Text = "batch-match";
                BatchButton(window, "搜索").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                break;
            case "favorites": SetBatchCheck(Field<CheckBox>(window, "favoritesOnly"), true); break;
            case "removed": SetBatchCheck(Field<CheckBox>(window, "includeRemoved"), true); break;
        }
        await Until(() => !Field<bool>(window, "busy") && Field<ListBox>(window, "list").Items.Count == expectedRows);
        Assert.Empty(BatchChecked(window));
        Assert.All(BatchBoxes(window).Values, box => Assert.False(box.IsChecked));
        Assert.False(Field<Button>(window, "deleteChecked").IsEnabled);
    });

    [Fact]
    public Task BatchDeletingFinalPageReturnsToPreviousPage() => WithBatchHistory(51, async (window, service, _) =>
    {
        Field<Button>(window, "next").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => Field<int>(window, "offset") == 50 && BatchBoxes(window).Count == 1 && !Field<bool>(window, "busy"));
        Guid removed = BatchBoxes(window).Keys.Single();
        SetBatchCheck(Field<CheckBox>(window, "selectPage"), true);
        await window.View.DeleteCheckedAsync(entries =>
        {
            Assert.Equal(removed, Assert.Single(entries).Id);
            return true;
        });
        Assert.Equal(0, Field<int>(window, "offset"));
        Assert.Equal(50, Field<ListBox>(window, "list").Items.Count);
        Assert.True(Field<Grid>(window, "results").IsVisible);
        Assert.False(Field<StackPanel>(window, "emptyState").IsVisible);
        Assert.False(Field<Button>(window, "next").IsEnabled);
        Assert.Empty(BatchChecked(window));
        Assert.DoesNotContain(removed, await service.ReadAsync(repository => repository.List(includeRemoved: true).Select(entry => entry.Id).ToArray()));
    });

    [Fact]
    public Task BatchDeletingEveryRecordShowsEmptyState() => WithBatchHistory(3, async (window, service, _) =>
    {
        SetBatchCheck(Field<CheckBox>(window, "selectPage"), true);
        await window.View.DeleteCheckedAsync(entries => { Assert.Equal(3, entries.Count); return true; });
        Assert.Empty(await service.ReadAsync(repository => repository.List(includeRemoved: true)));
        Assert.Empty(Field<ListBox>(window, "list").Items);
        Assert.Empty(BatchChecked(window));
        Assert.Empty(BatchBoxes(window));
        Assert.False(Field<Grid>(window, "results").IsVisible);
        Assert.True(Field<StackPanel>(window, "emptyState").IsVisible);
        Assert.False(Field<Button>(window, "deleteChecked").IsEnabled);
        Assert.False(Field<Button>(window, "previous").IsEnabled);
        Assert.False(Field<Button>(window, "next").IsEnabled);
    });

    [Theory]
    [InlineData(1120, 820)]
    [InlineData(683, 360)]
    public Task PopulatedBatchControlsRemainReachableAtNormalAndCompactSizes(int width, int height) => WithBatchHistory(3, async (window, _, _) =>
    {
        window.MinWidth = window.MinHeight = 0;
        window.Width = width; window.Height = height;
        await BatchLayoutIdle();
        window.UpdateLayout();
        var list = Field<ListBox>(window, "list");
        var row = Assert.IsType<ListBoxItem>(list.Items[0]);
        list.ScrollIntoView(row);
        await BatchLayoutIdle();
        var checkbox = BatchBoxes(window)[Assert.IsType<Guid>(row.Tag)];
        Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(checkbox)));
        SetBatchCheck(checkbox, true);
        await BatchLayoutIdle();
        Assert.Contains("· 已勾选", Field<TextBlock>(window, "previewState").Text);
        AssertBatchVisible(Field<Button>(window, "deleteChecked"), window);
        AssertBatchVisible(Field<TextBlock>(window, "selectionSummary"), window);
        AssertBatchVisible(Field<TextBox>(window, "search"), window);
        if (width < 700)
        {
            var compact = Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "整理当前图片");
            AssertBatchVisible(compact, window);
        }
        var thumbnail = Descendants<Image>(row).Single();
        if (width < 700) Assert.InRange(thumbnail.ActualWidth, 40, 56);
        foreach (FrameworkElement control in new FrameworkElement[]
        {
            checkbox, Field<CheckBox>(window, "selectPage"), Field<Button>(window, "deleteChecked"), Field<TextBlock>(window, "selectionSummary")
        })
        {
            control.BringIntoView();
            await BatchLayoutIdle();
            AssertBatchVisible(control, window);
        }
        Assert.True(list.ActualHeight >= 80, $"History list is only {list.ActualHeight} pixels high.");
        Assert.True(Field<Button>(window, "deleteChecked").IsEnabled);
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_HISTORY_EVIDENCE");
        if (!string.IsNullOrWhiteSpace(evidence))
        {
            Directory.CreateDirectory(evidence);
            foreach (var scroll in Descendants<ScrollViewer>(window)) scroll.ScrollToTop();
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.Render);
            await BatchLayoutIdle();
            window.UpdateLayout();
            var image = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            image.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var output = File.Create(Path.Combine(evidence, $"history-batch-{width}x{height}.png"));
            encoder.Save(output);
        }
    });

    private static Task WithBatchHistory(int count, Func<HistoryWindow, HistoryService, Guid[], Task> action) => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        Guid[] ids = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray();
        byte[] png = ImageTransfer.EncodePng(Fixture(8, 8));
        await service.ReadAsync(repository =>
        {
            for (int index = 0; index < ids.Length; index++)
                repository.Save(png, new HistoryMetadata(Id: ids[index], Favorite: index % 2 == 0,
                    Tags: index < 2 ? ["batch-match"] : [],
                    CapturedAtUtc: DateTimeOffset.UtcNow.AddMinutes(index - count)));
            return true;
        });
        var window = new HistoryWindow(service, (_, _) => { }, _ => { }, log) { ShowActivated = false };
        window.SourceInitialized += (_, _) => ((System.Windows.Interop.HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        try
        {
            window.Show();
            await Until(() => Field<ListBox>(window, "list").Items.Count == Math.Min(count, 50) && !Field<bool>(window, "busy"));
            await action(window, service, ids);
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    private static Dictionary<Guid, HistoryEntry> BatchChecked(HistoryWindow window) => Field<Dictionary<Guid, HistoryEntry>>(window, "checkedEntries");
    private static Dictionary<Guid, CheckBox> BatchBoxes(HistoryWindow window) => Field<Dictionary<Guid, CheckBox>>(window, "selectionBoxes");
    private static Button BatchButton(HistoryWindow window, string content) => Descendants<Button>(window).Single(button => Equals(button.Content, content));
    private static void SetBatchCheck(CheckBox checkbox, bool value)
    {
        checkbox.IsChecked = value;
        checkbox.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }
    private static async Task BatchLayoutIdle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(30, TestContext.Current.CancellationToken);
    }
    private static void AssertBatchVisible(FrameworkElement control, HistoryWindow window)
    {
        Assert.True(control.IsVisible);
        Assert.True(control.ActualWidth > 0 && control.ActualHeight > 0);
        void Within(FrameworkElement root)
        {
            Rect bounds = control.TransformToAncestor(root).TransformBounds(new Rect(control.RenderSize));
            Assert.True(bounds.Left >= -.5 && bounds.Top >= -.5 && bounds.Right <= root.ActualWidth + .5 && bounds.Bottom <= root.ActualHeight + .5,
                $"{control.GetType().Name} {bounds} outside {root.GetType().Name} {root.ActualWidth}x{root.ActualHeight}");
        }
        Within((FrameworkElement)window.Content);
        for (DependencyObject? parent = VisualTreeHelper.GetParent(control); parent is not null && parent != window; parent = VisualTreeHelper.GetParent(parent))
            if (parent is ScrollContentPresenter presenter) Within(presenter);
    }
}
