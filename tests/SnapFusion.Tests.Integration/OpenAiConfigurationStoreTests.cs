using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed class OpenAiConfigurationStoreTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("SnapFusion-ai-settings-").FullName;

    [Fact]
    public async Task OpenAiConfigurationEncryptsOnlyLocallyAndNeverExportsTheSecret()
    {
        string key = "test-fixture-" + Guid.NewGuid().ToString("N");
        var store = new OpenAiConfigurationStore(directory);
        Assert.False(store.IsConfigured);
        Assert.Null(store.Read());
        store.Save(key, "test-vision-model");
        string dataFile = Assert.Single(Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories));
        string envelope = await File.ReadAllTextAsync(dataFile, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(key, envelope, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.ASCII.GetBytes(key)), envelope, StringComparison.Ordinal);
        var restored = new OpenAiConfigurationStore(directory);
        var config = Assert.IsType<OpenAiUserConfiguration>(restored.Read());
        Assert.Equal(key, config.ApiKey);
        Assert.DoesNotContain(key, config.ToString(), StringComparison.Ordinal);
        Assert.Equal("test-vision-model", config.Model);
        restored.UpdateModel("test-vision-2");
        Assert.Equal("test-vision-2", store.ReadModel());
        Assert.Equal(key, store.Read()!.ApiKey);
        var appSettings = Path.Combine(directory, "config.json");
        new AppSettingsStore(appSettings).Save(new AppSettings());
        Assert.DoesNotContain(key, await File.ReadAllTextAsync(appSettings, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Directory.CreateDirectory(Path.Combine(directory, "logs"));
        var archivePath = Path.Combine(directory, "diagnostic.zip");
        await DiagnosticExport.SaveAsync(Path.Combine(directory, "logs"), archivePath);
        using (var archive = ZipFile.OpenRead(archivePath))
        {
            Assert.DoesNotContain(archive.Entries, item => item.FullName.Contains("openai", StringComparison.OrdinalIgnoreCase));
            foreach (var entry in archive.Entries)
            {
                using var reader = new StreamReader(entry.Open());
                Assert.DoesNotContain(key, await reader.ReadToEndAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
            }
        }
        restored.Remove();
        Assert.False(store.IsConfigured);
        Assert.Null(store.Read());
        Assert.True(File.Exists(appSettings));
    }

    [Fact]
    public void OpenAiConfigurationFailsClosedWithoutDestroyingPriorValidSettings()
    {
        var store = new OpenAiConfigurationStore(directory);
        const string key = "fixture-token-value";
        store.Save(key, "test-original");
        Assert.Throws<ArgumentException>(() => store.Save("fake" + Environment.NewLine + "bad", "test"));
        Assert.Throws<ArgumentException>(() => store.UpdateModel("not a/model"));
        Assert.Equal(key, store.Read()!.ApiKey);
        Assert.Equal("test-original", store.ReadModel());

        var file = Assert.Single(Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories));
        File.WriteAllText(file, JsonSerializer.Serialize(new { Version = 1, Model = "test", ProtectedKey = new byte[] { 1, 2, 3 } }));
        Assert.Throws<InvalidDataException>(() => store.Read());
        store.Save("new-fake-token", "test-2");
        Assert.Equal("new-fake-token", store.Read()!.ApiKey);
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
