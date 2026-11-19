using System.IO;
using System.Windows.Controls;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.History;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed partial class HistoryWindowTests
{
    [Fact]
    public Task SearchFavoritesTagsAndPaginationUseTheRealHistoryWindow() => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        byte[] png = ImageTransfer.EncodePng(Fixture(8, 8));
        Guid favorite = Guid.Empty;
        var betaIds = new HashSet<Guid>();
        await service.ReadAsync(repository =>
        {
            for (int index = 0; index < 60; index++)
            {
                var id = Guid.NewGuid();
                if (index == 7) favorite = id;
                if (index % 2 == 1) betaIds.Add(id);
                repository.Save(png, new HistoryMetadata(Id: id, SourceApp: index % 3 == 0 ? "app-one.exe" : "app-two.exe",
                    Favorite: index == 7, Tags: index % 2 == 0 ? ["alpha"] : ["beta"]));
            }
            return true;
        });
        var window = new HistoryWindow(service, (_, _) => { }, _ => { }, log) { ShowActivated = false };
        try
        {
            window.Show();
            var list = Field<ListBox>(window, "list");
            var search = Field<TextBox>(window, "search");
            var favoritesOnly = Field<CheckBox>(window, "favoritesOnly");
            var tags = Field<TextBox>(window, "tags");
            await Until(() => list.Items.Count == 50);
            Click(window, "下一页");
            await Until(() => list.Items.Count == 10);
            Assert.Contains("第 2 页", Field<TextBlock>(window, "status").Text);

            Click(window, "上一页");
            await Until(() => list.Items.Count == 50);
            search.Text = "beta"; Click(window, "搜索");
            await Until(() => list.Items.Count == 30);
            Assert.Equal(betaIds.OrderBy(id => id), list.Items.Cast<ListBoxItem>().Select(row => (Guid)row.Tag).OrderBy(id => id));

            search.Text = ""; favoritesOnly.IsChecked = true; Click(window, "搜索");
            await Until(() => list.Items.Count == 1);
            Assert.Equal(favorite, Assert.IsType<Guid>(((ListBoxItem)list.Items[0]).Tag));
            Assert.Contains("第 1 页", Field<TextBlock>(window, "status").Text);

            favoritesOnly.IsChecked = false; Click(window, "搜索");
            await Until(() => list.Items.Count == 50);
            list.SelectedIndex = 0;
            await Until(() => Field<Image>(window, "preview").Source is not null);
            Guid selected = Assert.IsType<Guid>(((ListBoxItem)list.SelectedItem).Tag);
            tags.Text = "新标签" + Environment.NewLine + "共用";
            Click(window, "保存标签");
            await Until(() => Field<TextBlock>(window, "tagFeedback").Text.Contains("已保存"));
            var saved = await service.ReadAsync(repository => repository.Get(selected));
            Assert.NotNull(saved);
            Assert.Equal(["共用", "新标签"], saved!.Tags.OrderBy(value => value, StringComparer.Ordinal));

            search.Text = "新标签"; Click(window, "搜索");
            await Until(() => list.Items.Count == 1);
            Assert.Equal(selected, Assert.IsType<Guid>(((ListBoxItem)list.Items[0]).Tag));
            Assert.Equal(png, await service.ReadAsync(repository => repository.ReadPng(selected)));
        }
        finally { window.Close(); }
    });

    private static void Click(HistoryWindow window, string content) =>
        Descendants<Button>(window).Single(button => Equals(button.Content, content))
            .RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
}
