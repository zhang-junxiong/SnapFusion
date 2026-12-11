using System.IO.Compression;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Unit;

public sealed class InPlaceUpdateArchiveTests
{
    [Theory]
    [InlineData("../outside.dll")]
    [InlineData("worker\\..\\outside.dll")]
    [InlineData("/outside.dll")]
    [InlineData("worker/NUL.txt")]
    [InlineData("file.exe:hidden")]
    [InlineData("名录./demo.dll")]
    [InlineData(".snapfusion-update-error.txt")]
    public void Invalid_windows_names_are_rejected(string name)
    {
        WithArchive([name], (zip, output) => Assert.Throws<InvalidDataException>(() =>
            InPlaceUpdate.Extract(zip, output, CancellationToken.None)));
    }

    [Fact]
    public void Case_alias_and_symbolic_link_are_rejected()
    {
        WithArchive(["worker/first.dll", "WORKER/FIRST.dll"], (zip, output) =>
            Assert.Throws<InvalidDataException>(() => InPlaceUpdate.Extract(zip, output, CancellationToken.None)));
        WithArchive(["link"], (zip, output) =>
            Assert.Throws<InvalidDataException>(() => InPlaceUpdate.Extract(zip, output, CancellationToken.None)), true);
    }

    [Fact]
    public void Nested_unicode_files_are_extracted_and_cancellation_stops_work()
    {
        WithArchive(["worker/正常.txt"], (zip, output) =>
        {
            Assert.Throws<OperationCanceledException>(() => InPlaceUpdate.Extract(zip, output, new CancellationToken(true)));
            InPlaceUpdate.Extract(zip, output, CancellationToken.None);
            Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(output, "worker", "正常.txt")));
        });
    }

    private static void WithArchive(string[] names, Action<ZipArchive,string> action, bool link = false)
    {
        using var memory = new MemoryStream();
        using (var create = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            foreach (var name in names)
            {
                var entry = create.CreateEntry(name);
                if (link) entry.ExternalAttributes = unchecked((int)0xA1FF0000);
                using var file = entry.Open();
                file.Write([1, 2, 3]);
            }
        }
        memory.Position = 0;
        using var archive = new ZipArchive(memory, ZipArchiveMode.Read);
        string stage = Directory.CreateTempSubdirectory("SnapFusion-archive-").FullName;
        try { action(archive, stage); }
        finally { Directory.Delete(stage, true); }
    }
}
