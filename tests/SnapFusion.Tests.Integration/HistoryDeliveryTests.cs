using System.IO;
using System.Windows;
using System.Windows.Controls;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Editor;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

public sealed partial class HistoryWindowTests
{
    [Fact]
    public Task HistoryPinCapacityFailureGivesTheCorrectRecoveryAndPreservesRecord() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        byte[] png = ImageTransfer.EncodePng(Fixture(32, 24));
        var entry = await service.ReadAsync(repository => repository.Save(png));
        using var pins = new PinManager(maxCount: 1); var existing = pins.Create(Fixture(16, 12)); existing.Topmost = false;
        var window = new HistoryWindow(service, (_, _) => { }, bitmap => pins.Create(bitmap), log) { ShowActivated = false };
        try
        {
            await ReadyDeliveryHistory(window); var preview = Field<Image>(window, "preview").Source;
            await ClickHistoryDelivery(window, "贴图");
            Assert.Contains("请先关闭部分贴图", Field<TextBlock>(window, "status").Text);
            Assert.DoesNotContain("重建索引", Field<TextBlock>(window, "status").Text);
            Assert.Same(existing, Assert.Single(pins.Windows)); Assert.Same(preview, Field<Image>(window, "preview").Source);
            Assert.Equal(png, await service.ReadAsync(repository => repository.ReadPng(entry.Id)));
            existing.Close(); await ClickHistoryDelivery(window, "贴图");
            var created = Assert.Single(pins.Windows); created.Topmost = false; Assert.Equal(32, created.GetImage().PixelWidth);
            Assert.DoesNotContain("上限", Field<TextBlock>(window, "status").Text);
            string diagnostics = File.ReadAllText(Path.Combine(directory.Path, "logs", "diagnostics.jsonl"));
            Assert.Contains("HistoryDeliveryFailed", diagnostics); Assert.DoesNotContain("HistoryReadFailed", diagnostics);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task HistoryEditorDeliveryFailureOrCancellationKeepsSelectionAndCanRetry(bool restore, bool cancel) => OnSta(async () =>
    {
        using var directory = new TestDirectory(); var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        byte[] png = ImageTransfer.EncodePng(Fixture(32, 24)); var document = new AnnotationDocument(32, 24);
        var entry = await service.ReadAsync(repository => repository.Save(png, editableData: new(png, document.ToJson())));
        bool fail = true; int deliveries = 0;
        void Deliver()
        {
            if (fail) { if (cancel) throw new OperationCanceledException(); throw new InvalidOperationException("private-fixture-path-and-content"); }
            deliveries++;
        }
        var window = new HistoryWindow(service, (_, _) => Deliver(), _ => { }, log, (_, _, _) => Deliver()) { ShowActivated = false };
        try
        {
            await ReadyDeliveryHistory(window); var selected = Field<ListBox>(window, "list").SelectedItem;
            string action = restore ? "恢复原图和标注" : "打开编辑";
            await ClickHistoryDelivery(window, action);
            string feedback = Field<TextBlock>(window, "status").Text;
            Assert.Contains(cancel ? "已取消" : "可重试", feedback); Assert.DoesNotContain("重建索引", feedback);
            Assert.DoesNotContain("private-fixture", feedback); Assert.Equal(0, deliveries);
            Assert.Same(selected, Field<ListBox>(window, "list").SelectedItem);
            Assert.Equal(png, await service.ReadAsync(repository => repository.ReadPng(entry.Id)));
            fail = false; await ClickHistoryDelivery(window, action); Assert.Equal(1, deliveries);
            Assert.DoesNotContain("未完成", Field<TextBlock>(window, "status").Text);
            string path = Path.Combine(directory.Path, "logs", "diagnostics.jsonl");
            string diagnostics = File.Exists(path) ? File.ReadAllText(path) : "";
            Assert.DoesNotContain("private-fixture", diagnostics); Assert.DoesNotContain("HistoryReadFailed", diagnostics);
            if (!cancel) Assert.Contains("HistoryDeliveryFailed", diagnostics);
        }
        finally { window.Close(); }
    });

    private static async Task ReadyDeliveryHistory(HistoryWindow window)
    {
        window.Show(); await Until(() => Field<ListBox>(window, "list").Items.Count == 1);
        Field<ListBox>(window, "list").SelectedIndex = 0;
        await Until(() => Field<Image>(window, "preview").Source is not null && !Field<bool>(window, "busy"));
    }

    private static async Task ClickHistoryDelivery(HistoryWindow window, string action)
    {
        Descendants<Button>(window).Single(button => Equals(button.Content, action)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => !Field<bool>(window, "busy"));
    }
}
