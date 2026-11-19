using System.Text;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Unit;

public sealed class LocalDataExtensionTests
{
    private const string Manifest = """
        {"schemaVersion":1,"id":"sample.clean-frame","name":"清爽边框","license":"CC0-1.0",
         "source":"SnapFusion bundled example","description":"可撤销的留白和边框",
         "outputStyle":{"padding":24,"backgroundColor":"#FFFFFF","borderWidth":1,"borderColor":"#D8DEE4"}}
        """;

    [Fact]
    public void ExplicitImportIsDisabledAndDoesNotChangeTheSource()
    {
        using var files = new Fixture();
        string source = Path.Combine(files.Root, "source.json"); File.WriteAllText(source, Manifest);
        byte[] original = File.ReadAllBytes(source);
        Assert.Empty(files.Store.Load()); Assert.False(File.Exists(files.Catalog));
        files.Store.Import(LocalDataExtensionStore.ReadManifest(source));
        var saved = Assert.Single(new LocalDataExtensionStore(files.Catalog).Load());
        Assert.False(saved.Enabled); Assert.Equal("sample.clean-frame", saved.Manifest.Id);
        Assert.Equal(original, File.ReadAllBytes(source));
        files.Store.SetEnabled(saved.Manifest.Id, true);
        Assert.True(Assert.Single(new LocalDataExtensionStore(files.Catalog).Load()).Enabled);
        files.Store.SetEnabled(saved.Manifest.Id, false);
        Assert.False(Assert.Single(files.Store.Load()).Enabled);
        files.Store.Remove(saved.Manifest.Id);
        Assert.Empty(files.Store.Load()); Assert.Equal(original, File.ReadAllBytes(source));
    }

    [Fact]
    public void ReplacingAnIdRequiresExplicitConsentAndResetsEnablement()
    {
        using var files = new Fixture(); var manifest = Parse(Manifest);
        files.Store.Import(manifest); files.Store.SetEnabled(manifest.Id, true);
        byte[] before = File.ReadAllBytes(files.Catalog);
        var changed = manifest with { Name = "另一组参数", OutputStyle = manifest.OutputStyle with { Padding = 40 } };
        Assert.Throws<InvalidOperationException>(() => files.Store.Import(changed));
        Assert.Equal(before, File.ReadAllBytes(files.Catalog));
        files.Store.Import(changed, replaceExisting: true);
        var replaced = Assert.Single(files.Store.Load());
        Assert.False(replaced.Enabled); Assert.Equal(40, replaced.Manifest.OutputStyle.Padding);
    }

    [Theory]
    [InlineData("{", "invalid syntax")]
    [InlineData("{}", "missing required fields")]
    [InlineData("null", "missing object")]
    public void InvalidManifestCannotMutateTheCatalog(string invalid, string reason)
    {
        using var files = new Fixture(); files.Store.Import(Parse(Manifest));
        byte[] before = File.ReadAllBytes(files.Catalog);
        Assert.Throws<InvalidDataException>(() => Parse(invalid));
        Assert.Equal(before, File.ReadAllBytes(files.Catalog)); Assert.NotEmpty(reason);
    }

    [Theory]
    [InlineData("\"schemaVersion\":1", "\"schemaVersion\":2")]
    [InlineData("\"schemaVersion\":1", "\"schemaVersion\":1,\"schemaVersion\":1")]
    [InlineData("\"id\":\"sample.clean-frame\"", "\"id\":\"../outside\"")]
    [InlineData("\"id\":\"sample.clean-frame\"", "\"id\":\"Sample\"")]
    [InlineData("\"name\":\"清爽边框\"", "\"name\":\"\"")]
    [InlineData("\"license\":\"CC0-1.0\"", "\"license\":null")]
    [InlineData("\"source\":\"SnapFusion bundled example\"", "\"source\":\"bad\\u0000source\"")]
    [InlineData("\"padding\":24", "\"padding\":513")]
    [InlineData("\"padding\":24", "\"padding\":-1")]
    [InlineData("\"borderWidth\":1", "\"borderWidth\":129")]
    [InlineData("\"borderWidth\":1", "\"borderWidth\":0.5")]
    [InlineData("\"backgroundColor\":\"#FFFFFF\"", "\"backgroundColor\":\"Red\"")]
    [InlineData("\"borderColor\":\"#D8DEE4\"", "\"borderColor\":\"#GG0000\"")]
    [InlineData("\"schemaVersion\":1", "\"schemaVersion\":1,\"executable\":\"run.exe\"")]
    [InlineData("\"padding\":24", "\"padding\":24,\"script\":\"code\"")]
    [InlineData("\"schemaVersion\":1", "\"schemaVersion\":1,\"enabled\":true")]
    public void ProtocolRejectsUnsupportedOrAmbiguousInput(string original, string replacement) =>
        Assert.Throws<InvalidDataException>(() => Parse(Manifest.Replace(original, replacement, StringComparison.Ordinal)));

    [Fact]
    public void TransparentBackgroundAndZeroBorderRemainValidAndExact()
    {
        using var files = new Fixture();
        var manifest = Parse(Manifest) with { OutputStyle = new() { Padding = 0, BackgroundColor = null, BorderWidth = 0, BorderColor = "#00000000" } };
        files.Store.Import(manifest);
        Assert.Equal(manifest, Assert.Single(files.Store.Load()).Manifest);
    }

    [Fact]
    public void Utf8BomFromWindowsEditorsDoesNotChangeTheManifest()
    {
        byte[] json = Encoding.UTF8.GetBytes(Manifest);
        Assert.Equal(Parse(Manifest), LocalDataExtensionStore.ParseManifest([0xEF, 0xBB, 0xBF, .. json]));
    }

    [Fact]
    public void OversizeInputAndCatalogCapacityAreBounded()
    {
        Assert.Throws<InvalidDataException>(() => LocalDataExtensionStore.ParseManifest(new byte[LocalDataExtensionStore.MaximumManifestBytes + 1]));
        using var files = new Fixture(); var manifest = Parse(Manifest);
        for (int index = 0; index < LocalDataExtensionStore.MaximumExtensions; index++) files.Store.Import(manifest with { Id = "sample." + index });
        byte[] before = File.ReadAllBytes(files.Catalog);
        Assert.Throws<InvalidDataException>(() => files.Store.Import(manifest));
        Assert.Equal(before, File.ReadAllBytes(files.Catalog));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"schemaVersion\":2,\"extensions\":[]}")]
    [InlineData("{\"schemaVersion\":1,\"extensions\":null}")]
    [InlineData("{\"schemaVersion\":1,\"extensions\":[null]}")]
    public void CorruptCatalogIsPreservedAndCannotBeSilentlyReplaced(string broken)
    {
        using var files = new Fixture(); File.WriteAllText(files.Catalog, broken);
        byte[] before = File.ReadAllBytes(files.Catalog);
        Assert.Throws<InvalidDataException>(() => files.Store.Load());
        Assert.Throws<InvalidDataException>(() => files.Store.Import(Parse(Manifest)));
        Assert.Throws<InvalidDataException>(() => files.Store.SetEnabled("sample.clean-frame", true));
        Assert.Equal(before, File.ReadAllBytes(files.Catalog));
    }

    [Fact]
    public void FailedPersistenceKeepsThePreviousEnablementAndCleansItsTemporaryFile()
    {
        using var files = new Fixture(); var manifest = Parse(Manifest); files.Store.Import(manifest);
        byte[] before = File.ReadAllBytes(files.Catalog);
        using (var locked = new FileStream(files.Catalog, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<IOException>(() => files.Store.SetEnabled(manifest.Id, true));
        Assert.Equal(before, File.ReadAllBytes(files.Catalog)); Assert.False(Assert.Single(files.Store.Load()).Enabled);
        Assert.Empty(Directory.EnumerateFiles(files.Root, "*.tmp"));
    }

    private static DataExtensionManifest Parse(string json) => LocalDataExtensionStore.ParseManifest(Encoding.UTF8.GetBytes(json));
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "SnapFusion-data-extension-" + Guid.NewGuid().ToString("N"));
        public string Catalog => Path.Combine(Root, "catalog.json");
        public LocalDataExtensionStore Store { get; }
        public Fixture() { Directory.CreateDirectory(Root); Store = new(Catalog); }
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
