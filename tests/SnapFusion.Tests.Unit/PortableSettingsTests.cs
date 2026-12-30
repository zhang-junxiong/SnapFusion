using System.Text;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Unit;

public sealed class PortableSettingsTests
{
    [Fact]
    public void RoundTripCarriesAppearanceAndShortcutsButNeverMachinePolicy()
    {
        var from = new AppSettings { Theme="Dark", QuickTextHotkeyEnabled=true, RestorePins=true,
            StartupEnabled=true, SourceAppEnabled=true, HistoryOcrIndexEnabled=true, MagnifierScale=12,QuickAnnotationColor="#417BCC" };
        var local = new AppSettings { SensitiveMode=true,HistoryEnabled=false,HistoryMaxMiB=1024 };
        var json = PortableSettings.Export(from);
        var restored = PortableSettings.Import(json,local);
        Assert.Equal(local with {Theme="Dark",QuickTextHotkeyEnabled=true,MagnifierScale=12,QuickAnnotationColor="#417BCC"},restored);
        Assert.DoesNotContain("startupEnabled",Encoding.UTF8.GetString(json));
        Assert.DoesNotContain("sensitiveMode",Encoding.UTF8.GetString(json));
        Assert.Contains("框选提字快捷键", PortableSettings.Changes(local, restored));
        Assert.Equal(restored, PortableSettings.Import(PortableSettings.Export(restored),restored));
    }

    [Theory]
    [InlineData("{\"schemaVersion\":5,\"theme\":\"Light\"}")]
    [InlineData("{\"schemaVersion\":2,\"theme\":\"Dark\",\"theme\":\"System\"}")]
    [InlineData("{\"schemaVersion\":2,\"theme\":\"Unknown\"}")]
    [InlineData("{\"schemaVersion\":2,\"secret\":\"no\",\"theme\":\"Dark\"}")]
    [InlineData("{\"schemaVersion\":2,\"quickAnnotationColor\":\"abcd\"}")]
    [InlineData("{\"schemaVersion\":2,\"captureKey\":123}")]
    public void RejectsNonportableOrConflictingInputs(string json) =>
        Assert.Throws<InvalidDataException>(() => PortableSettings.Import(Encoding.UTF8.GetBytes(json),new()));

    [Fact]
    public async Task AFailedRestorePreservesItsSourceUntilTheTransactionCommits()
    {
        string dir = Directory.CreateTempSubdirectory("SnapFusion-restore-").FullName;
        try
        {
            string file = Path.Combine(dir,"settings.json");
            var from = new AppSettings { Theme="Dark" };
            var current = new AppSettings { Theme="Light" };
            PortableSettings.Write(file,from);
            Assert.Equal("busy",await PortableSettings.ApplyWithBackupAsync(file,current,() =>
            {
                Assert.Equal(current,PortableSettings.Read(file,new()));
                return Task.FromResult<string?>("busy");
            }));
            Assert.Equal(from,PortableSettings.Read(file,new()));
            await Assert.ThrowsAsync<IOException>(() => PortableSettings.ApplyWithBackupAsync(file,current,() => throw new IOException()));
            Assert.Equal(from,PortableSettings.Read(file,new()));
            Assert.Null(await PortableSettings.ApplyWithBackupAsync(file,current,() => Task.FromResult<string?>(null)));
            Assert.Equal(current,PortableSettings.Read(file,new()));
            Assert.Single(Directory.EnumerateFiles(dir));
        }
        finally { Directory.Delete(dir,true); }
    }

    [Fact]
    public void ExistingFileSurvivesExportAndAnExplicitBackupCanBeRestored()
    {
        string dir = Directory.CreateTempSubdirectory("SnapFusion-portable-").FullName;
        try
        {
            var path=Path.Combine(dir,"example.json");
            PortableSettings.Write(path,new AppSettings { Theme="System" });
            Assert.Throws<IOException>(()=>PortableSettings.Write(path,new AppSettings()));
            Assert.Equal("System",PortableSettings.Read(path,new()).Theme);
            PortableSettings.Write(path,new AppSettings{Theme="Dark"},true);
            Assert.Equal("Dark",PortableSettings.Read(path,new()).Theme);
            Assert.Single(Directory.EnumerateFiles(dir));
            Assert.Throws<InvalidDataException>(() => PortableSettings.Import(new byte[65537],new()));
        }
        finally {Directory.Delete(dir,true);}
    }
}
