using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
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
    [Theory]
    [InlineData(50)]
    [InlineData(100)]
    public Task FullFinalPageDoesNotOfferAnEmptyNextPage(int count) => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        byte[] png = ImageTransfer.EncodePng(Fixture(8, 8));
        await service.ReadAsync(repository =>
        {
            for (int index = 0; index < count; index++) repository.Save(png);
            return true;
        });
        var window = new HistoryWindow(service, (_, _) => { }, _ => { }, log) { ShowActivated = false };
        try
        {
            window.Show();
            await Until(() => Field<ListBox>(window, "list").Items.Count == 50 && !Field<bool>(window, "busy"));
            var next = Field<Button>(window, "next");
            if (count == 100)
            {
                Assert.True(next.IsEnabled);
                next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => Field<int>(window, "offset") == 50 && !Field<bool>(window, "busy"));
            }
            Assert.False(next.IsEnabled);
            Assert.Equal(50, Field<ListBox>(window, "list").Items.Count);
            Assert.True(Field<Grid>(window, "results").IsVisible);
            Assert.False(Field<StackPanel>(window, "emptyState").IsVisible);
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Fact]
    public Task RemovingLastResultOnLastPageReturnsToPopulatedPreviousPage() => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        byte[] png = ImageTransfer.EncodePng(Fixture(8, 8));
        await service.ReadAsync(repository =>
        {
            for (int index = 0; index < 51; index++) repository.Save(png);
            return true;
        });
        var window = new HistoryWindow(service, (_, _) => { }, _ => { }, log) { ShowActivated = false };
        try
        {
            window.Show();
            await Until(() => Field<ListBox>(window, "list").Items.Count == 50 && !Field<bool>(window, "busy"));
            Field<Button>(window, "next").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => Field<ListBox>(window, "list").Items.Count == 1 && !Field<bool>(window, "busy"));
            var last = Assert.IsType<ListBoxItem>(Field<ListBox>(window, "list").Items[0]);
            await service.RemoveAsync(Assert.IsType<Guid>(last.Tag), permanently: false);
            await window.View.RefreshPageAsync();
            Assert.Equal(0, Field<int>(window, "offset"));
            Assert.Equal(50, Field<ListBox>(window, "list").Items.Count);
            Assert.True(Field<Grid>(window, "results").IsVisible);
            Assert.False(Field<StackPanel>(window, "emptyState").IsVisible);
            Assert.False(Field<Button>(window, "next").IsEnabled);
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Fact]
    public Task PortraitThumbnailIsBoundedAndOneCorruptImageDoesNotBlockOtherRows() => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        CancellationToken token = TestContext.Current.CancellationToken;
        Guid portrait = Guid.NewGuid(), landscape = Guid.NewGuid(), corrupt = Guid.NewGuid();
        byte[] portraitPng = ImageTransfer.EncodePng(Fixture(64, 512));
        byte[] landscapePng = ImageTransfer.EncodePng(Fixture(128, 32));
        await service.ReadAsync(repository =>
        {
            repository.Save(portraitPng, new HistoryMetadata(Id: portrait), token);
            repository.Save(landscapePng, new HistoryMetadata(Id: landscape), token);
            repository.Save(landscapePng, new HistoryMetadata(Id: corrupt), token);
            return true;
        }, token);
        File.WriteAllBytes(Path.Combine(directory.Path, "history", "images", corrupt.ToString("N") + ".png"), [1, 2, 3]);
        var window = new HistoryWindow(service, (_, _) => { }, _ => { }, log) { ShowActivated = false };
        try
        {
            window.Show();
            await Until(() => Descendants<ListBox>(window).SingleOrDefault()?.Items.Count == 3);
            var list = Descendants<ListBox>(window).Single();
            ListBoxItem Row(Guid id) => list.Items.Cast<ListBoxItem>().Single(item => Equals(item.Tag, id));
            await Until(() => Descendants<Image>(Row(portrait)).Any(image => image.Source is BitmapSource) &&
                Descendants<Image>(Row(landscape)).Any(image => image.Source is BitmapSource) &&
                Descendants<TextBlock>(Row(corrupt)).Any(text => text.Text == "图片不可用"));
            var thumbnail = Assert.IsAssignableFrom<BitmapSource>(Descendants<Image>(Row(portrait)).Single().Source);
            Assert.InRange(thumbnail.PixelWidth, 1, 96); Assert.Equal(96, thumbnail.PixelHeight);
            Assert.True(thumbnail.IsFrozen);
            Assert.Null(Descendants<Image>(Row(corrupt)).Single().Source);
            Assert.True(list.IsEnabled);
            Assert.Equal(3, list.Items.Count);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task ClosingWithTheNextPageQueuedCancelsItWithoutRepopulatingTheWindow() => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        CancellationToken token = TestContext.Current.CancellationToken;
        byte[] png = ImageTransfer.EncodePng(Fixture(8, 8));
        await service.ReadAsync(repository =>
        {
            for (int index = 0; index < 51; index++) repository.Save(png, cancellationToken: token);
            return true;
        }, token);
        var window = new HistoryWindow(service, (_, _) => { }, _ => { }, log) { ShowActivated = false };
        using var release = new ManualResetEventSlim();
        Task<bool>? heldRead = null;
        try
        {
            window.Show();
            await Until(() => Descendants<ListBox>(window).SingleOrDefault()?.Items.Count == 50 &&
                Descendants<Button>(window).SingleOrDefault(button => Equals(button.Content, "下一页"))?.IsEnabled == true);
            var list = Descendants<ListBox>(window).Single();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            heldRead = service.ReadAsync(_ => { entered.TrySetResult(); return release.Wait(TimeSpan.FromSeconds(10), token); }, token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            Descendants<Button>(window).Single(button => Equals(button.Content, "下一页")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Close(); release.Set();
            Assert.True(await heldRead);
            await service.ReadAsync(repository => repository.List(1).Count, token);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Empty(list.Items);
            Assert.False(window.IsVisible);
        }
        finally
        {
            release.Set(); window.Close();
            if (heldRead is not null) await heldRead;
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ChangingSelectionClearsOldPreviewAndGatesOnlyImageActions(bool corruptTarget) => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        Guid first = Guid.NewGuid(), second = Guid.NewGuid(), opened = Guid.Empty;
        await service.ReadAsync(repository =>
        {
            repository.Save(ImageTransfer.EncodePng(Fixture(32, 16)), new HistoryMetadata(Id: first));
            repository.Save(ImageTransfer.EncodePng(Fixture(16, 32)), new HistoryMetadata(Id: second)); return true;
        });
        var window = new HistoryWindow(service, (entry, _) => opened = entry.Id, _ => { }, log) { ShowActivated = false };
        window.SourceInitialized += (_, _) => ((System.Windows.Interop.HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        using var release = new ManualResetEventSlim(); Task<bool>? held = null;
        try
        {
            window.Show(); await Until(() => Field<ListBox>(window, "list").Items.Count == 2 && Field<ListBox>(window, "list").IsEnabled);
            var list = Field<ListBox>(window, "list"); var preview = Field<Image>(window, "preview");
            ListBoxItem Row(Guid id) => list.Items.Cast<ListBoxItem>().Single(row => Equals(row.Tag, id));
            Button FindButton(string name) => Descendants<Button>(window).Single(button => Equals(button.Content, name));
            list.SelectedItem = Row(first);
            await Until(() => preview.Source is BitmapSource bitmap && bitmap.PixelWidth == 32 && FindButton("打开编辑").IsEnabled);
            await Until(() => list.Items.Cast<ListBoxItem>().All(row => Descendants<Image>(row).Any(image => image.Source is BitmapSource)));
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            held = service.ReadAsync(_ => { entered.SetResult(); return release.Wait(TimeSpan.FromSeconds(10)); });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (corruptTarget) File.WriteAllBytes(Path.Combine(directory.Path, "history", "images", second.ToString("N") + ".png"), [1, 2, 3]);
            list.SelectedItem = Row(second);
            Assert.Null(preview.Source);
            foreach (string name in new[] { "打开编辑", "贴图", "导出…" }) Assert.False(FindButton(name).IsEnabled, name);
            Assert.True(FindButton("保存标签").IsEnabled); Assert.True(FindButton("永久删除内部副本").IsEnabled);
            Assert.Contains(Descendants<TextBlock>(window), text => text.IsVisible && text.Text.Contains("正在读取所选图片"));
            release.Set(); Assert.True(await held);
            if (corruptTarget)
            {
                await Until(() => Descendants<TextBlock>(window).Any(text => text.Text.Contains("此条图片缺失")));
                Assert.Null(preview.Source);
                foreach (string name in new[] { "打开编辑", "贴图", "导出…" }) Assert.False(FindButton(name).IsEnabled, name);
                Assert.True(FindButton("永久删除内部副本").IsEnabled); Assert.True(FindButton("保存标签").IsEnabled);
                list.SelectedItem = Row(first);
                await Until(() => preview.Source is BitmapSource bitmap && bitmap.PixelWidth == 32 && FindButton("打开编辑").IsEnabled);
            }
            else await Until(() => preview.Source is BitmapSource bitmap && bitmap.PixelWidth == 16 && FindButton("打开编辑").IsEnabled);
            Assert.DoesNotContain("此条图片缺失", Field<TextBlock>(window, "status").Text);
            FindButton("打开编辑").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => opened != Guid.Empty);
            Assert.Equal(corruptTarget ? first : second, opened);
        }
        finally { release.Set(); if (held is not null) await held; window.Close(); }
    });

    private static T Field<T>(HistoryWindow window, string name) => (T)typeof(HistoryView).GetField(name,
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window.View)!;

    private static async Task Until(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Expected history UI state was not reached.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static BitmapSource Fixture(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4]; Array.Fill(pixels, (byte)255);
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze(); return bitmap;
    }

    private static async Task OnSta(Func<Task> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint previous = SetThreadDpiAwarenessContext(new nint(-4));
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); completed.TrySetResult(); }
                catch (Exception error) { completed.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run(); SetThreadDpiAwarenessContext(previous);
        }) { IsBackground = true, Name = "SnapFusion isolated history window test" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(40), TestContext.Current.CancellationToken);
    }

    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SnapFusionHistoryWindowTests", Guid.NewGuid().ToString("N"));
        public void Dispose()
        {
            string allowed = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SnapFusionHistoryWindowTests")) + System.IO.Path.DirectorySeparatorChar;
            if (!System.IO.Path.GetFullPath(Path).StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe test cleanup path.");
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
