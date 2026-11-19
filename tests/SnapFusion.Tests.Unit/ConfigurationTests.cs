using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Unit;

public sealed class ConfigurationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "SnapFusionTests", Guid.NewGuid().ToString("N"));
    private string ConfigPath => Path.Combine(directory, "config.json");

    [Fact]
    public void MissingConfigUsesDefaultsWithoutWritingToDisk()
    {
        Assert.Equal(new AppSettings(), new AppSettingsStore(ConfigPath).Load().Settings);
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void ExistingSchemaTwoWithoutAspectFieldsKeepsTheDefaultSquare()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(ConfigPath, "{\"schemaVersion\":2}");
        var loaded = new AppSettingsStore(ConfigPath).Load();
        Assert.Null(loaded.WarningCode);
        Assert.Equal(1, loaded.Settings.CaptureAspectWidth);
        Assert.Equal(1, loaded.Settings.CaptureAspectHeight);
    }

    [Fact]
    public void CustomCaptureRatioRoundTripsThroughLocalSettings()
    {
        var store = new AppSettingsStore(ConfigPath);
        store.Save(new AppSettings { CaptureAspectWidth = 1000, CaptureAspectHeight = 711 });
        var loaded = store.Load();
        Assert.Null(loaded.WarningCode);
        Assert.Equal(1000, loaded.Settings.CaptureAspectWidth);
        Assert.Equal(711, loaded.Settings.CaptureAspectHeight);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(-1, 1)]
    [InlineData(1001, 1)]
    [InlineData(1, 1001)]
    public void InvalidCaptureRatioCannotReplaceValidConfiguration(int width, int height)
    {
        var store = new AppSettingsStore(ConfigPath);
        store.Save(new AppSettings());
        string original = File.ReadAllText(ConfigPath);
        Assert.Throws<InvalidDataException>(() => store.Save(new AppSettings { CaptureAspectWidth = width, CaptureAspectHeight = height }));
        Assert.Equal(original, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void AtomicReplacementPreservesPreviousVersionAndLeavesNoTemporaryFile()
    {
        var store = new AppSettingsStore(ConfigPath);
        store.Save(new AppSettings());
        var original = File.ReadAllText(ConfigPath);
        store.Save(new AppSettings { MagnifierScale = 12, CaptureHotkeyEnabled = false });
        Assert.Equal(12, store.Load().Settings.MagnifierScale);
        Assert.False(store.Load().Settings.CaptureHotkeyEnabled);
        Assert.Equal(original, File.ReadAllText(ConfigPath + ".bak"));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("{\"schemaVersion\":1,\"magnifierScale\":0}")]
    public void CorruptConfigurationIsPreservedAndDefaultsAreReported(string contents)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(ConfigPath, contents);
        var loaded = new AppSettingsStore(ConfigPath).Load();
        Assert.NotNull(loaded.WarningCode);
        Assert.Equal(new AppSettings(), loaded.Settings);
        Assert.Equal(contents, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void NewerVersionCannotBeSilentlyDowngraded()
    {
        Directory.CreateDirectory(directory);
        const string contents = "{\"schemaVersion\":3}";
        File.WriteAllText(ConfigPath, contents);
        var store = new AppSettingsStore(ConfigPath);
        Assert.Equal("CONFIG_NEWER_VERSION", store.Load().WarningCode);
        Assert.Throws<InvalidOperationException>(() => store.Save(new AppSettings()));
        Assert.Equal(contents, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void SchemaOneMigratesOnDiskPreservingCaptureAndOriginalBackup()
    {
        Directory.CreateDirectory(directory);
        const string original = """{"schemaVersion":1,"captureHotkeyEnabled":false,"captureModifiers":3,"captureKey":66,"includeWindowBorders":true,"magnifierScale":13,"startupEnabled":true,"restorePins":true}""";
        File.WriteAllText(ConfigPath, original);
        var result = new AppSettingsStore(ConfigPath).Load();
        Assert.Equal("CONFIG_MIGRATED", result.WarningCode);
        Assert.Equal(2, result.Settings.SchemaVersion);
        Assert.False(result.Settings.CaptureHotkeyEnabled);
        Assert.Equal(3u, result.Settings.CaptureModifiers);
        Assert.Equal(66u, result.Settings.CaptureKey);
        Assert.True(result.Settings.IncludeWindowBorders);
        Assert.Equal(13, result.Settings.MagnifierScale);
        Assert.True(result.Settings.HistoryEnabled);
        Assert.False(result.Settings.StartupEnabled);
        Assert.False(result.Settings.RestorePins);
        Assert.Equal(original, File.ReadAllText(ConfigPath + ".bak"));
        Assert.Null(new AppSettingsStore(ConfigPath).Load().WarningCode);
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public void BrokenPrimaryRestoresValidBackupWithoutOverwritingCorruptEvidence()
    {
        var store = new AppSettingsStore(ConfigPath);
        store.Save(new AppSettings { HistoryMaxMiB = 512, SensitiveMode = true });
        string backup = File.ReadAllText(ConfigPath);
        store.Save(new AppSettings { MagnifierScale = 12 });
        const string broken = "{private-invalid-configuration";
        File.WriteAllText(ConfigPath, broken);
        var result = store.Load();
        Assert.Equal("CONFIG_BACKUP_RECOVERED", result.WarningCode);
        Assert.True(result.Settings.SensitiveMode);
        Assert.Equal(512, result.Settings.HistoryMaxMiB);
        Assert.Equal(backup, File.ReadAllText(ConfigPath + ".bak"));
        Assert.Equal(broken, File.ReadAllText(Assert.Single(Directory.GetFiles(directory, "config.json.corrupt.*"))));
        Assert.Equal(result.Settings, new AppSettingsStore(ConfigPath).Load().Settings);
    }

    [Fact]
    public void RecoveryCanUseBackupWhenPrimaryIsMissing()
    {
        var store = new AppSettingsStore(ConfigPath);
        store.Save(new AppSettings { HistoryEnabled = false });
        File.Move(ConfigPath, ConfigPath + ".bak");
        var loaded = store.Load();
        Assert.Equal("CONFIG_BACKUP_RECOVERED", loaded.WarningCode);
        Assert.False(loaded.Settings.HistoryEnabled);
        Assert.True(File.Exists(ConfigPath));
    }

    [Fact]
    public void InvalidBackupCannotHideBrokenPrimaryOrBeReplacedImplicitly()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(ConfigPath, "bad primary");
        File.WriteAllText(ConfigPath + ".bak", "bad backup");
        var loaded = new AppSettingsStore(ConfigPath).Load();
        Assert.Equal("CONFIG_READ_FAILED", loaded.WarningCode);
        Assert.Equal("bad primary", File.ReadAllText(ConfigPath));
        Assert.Equal("bad backup", File.ReadAllText(ConfigPath + ".bak"));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public void SaveWithoutLoadAlsoProtectsFuturePrimaryAndFutureBackupRecoveryIsReadOnly()
    {
        Directory.CreateDirectory(directory);
        const string future = """{"schemaVersion":900,"futureData":"keep"}""";
        File.WriteAllText(ConfigPath, future);
        var store = new AppSettingsStore(ConfigPath);
        Assert.Throws<InvalidOperationException>(() => store.Save(new AppSettings()));
        Assert.True(store.IsReadOnly);
        Assert.Equal(future, File.ReadAllText(ConfigPath));
        File.Move(ConfigPath, ConfigPath + ".bak");
        File.WriteAllText(ConfigPath, "bad");
        var loaded = store.Load();
        Assert.True(loaded.IsReadOnly);
        Assert.Equal("CONFIG_BACKUP_NEWER_VERSION", loaded.WarningCode);
        Assert.Throws<InvalidOperationException>(() => store.Save(new AppSettings()));
        Assert.Equal("bad", File.ReadAllText(ConfigPath));
        Assert.Equal(future, File.ReadAllText(ConfigPath + ".bak"));
    }

    [Fact]
    public void LockedPrimaryRejectsAtomicReplacementAndLeavesNoTemporaryFile()
    {
        var store = new AppSettingsStore(ConfigPath);
        store.Save(new AppSettings());
        string original = File.ReadAllText(ConfigPath);
        using (var locked = new FileStream(ConfigPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<IOException>(() => store.Save(new AppSettings { SensitiveMode = true }));
        }
        Assert.Equal(original, File.ReadAllText(ConfigPath));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        store.Save(new AppSettings { SensitiveMode = true });
        Assert.True(store.Load().Settings.SensitiveMode);
    }

    [Fact]
    public void BackupCreationFailureDoesNotReplacePrimaryAndMigrationReportsUnsavedState()
    {
        Directory.CreateDirectory(directory);
        const string old = """{"schemaVersion":1,"magnifierScale":12}""";
        File.WriteAllText(ConfigPath, old);
        Directory.CreateDirectory(ConfigPath + ".bak");
        var store = new AppSettingsStore(ConfigPath);
        var loaded = store.Load();
        Assert.Equal("CONFIG_MIGRATION_SAVE_FAILED", loaded.WarningCode);
        Assert.Equal(12, loaded.Settings.MagnifierScale);
        Assert.Equal(2, loaded.Settings.SchemaVersion);
        Assert.Equal(old, File.ReadAllText(ConfigPath));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public void RecoveryWriteFailureStillUsesBackupAndPreservesBothFiles()
    {
        var store = new AppSettingsStore(ConfigPath);
        store.Save(new AppSettings { HistoryEnabled = false });
        store.Save(new AppSettings());
        string backup = File.ReadAllText(ConfigPath + ".bak");
        File.WriteAllText(ConfigPath, "broken");
        using (var locked = new FileStream(ConfigPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var loaded = store.Load();
            Assert.Equal("CONFIG_BACKUP_RECOVERY_SAVE_FAILED", loaded.WarningCode);
            Assert.False(loaded.Settings.HistoryEnabled);
        }
        Assert.Equal("broken", File.ReadAllText(ConfigPath));
        Assert.Equal(backup, File.ReadAllText(ConfigPath + ".bak"));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Theory]
    [InlineData("{\"schemaVersion\":\"future\"}")]
    [InlineData("{\"schemaVersion\":2,\"historyMaxMiB\":127}")]
    [InlineData("{\"schemaVersion\":2,\"captureKey\":123}")]
    [InlineData("{\"schemaVersion\":0}")]
    public void InvalidSchemaAndFieldsFallBackWithoutModifyingFile(string invalid)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(ConfigPath, invalid);
        var result = new AppSettingsStore(ConfigPath).Load();
        Assert.Equal("CONFIG_READ_FAILED", result.WarningCode);
        Assert.Equal(new AppSettings(), result.Settings);
        Assert.Equal(invalid, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void OversizedConfigurationIsBoundedAndNeverOverwrittenDuringLoad()
    {
        Directory.CreateDirectory(directory);
        using (var stream = File.Create(ConfigPath)) stream.SetLength(1024 * 1024 + 1);
        Assert.Equal("CONFIG_READ_FAILED", new AppSettingsStore(ConfigPath).Load().WarningCode);
        Assert.Equal(1024 * 1024 + 1, new FileInfo(ConfigPath).Length);
    }

    [Fact]
    public void EnabledHotkeysMustBeDistinctAndReservedF12IsAlwaysRejected()
    {
        new AppSettings().Validate();
        Assert.Throws<InvalidDataException>(() => (new AppSettings { PinVisibilityModifiers = 6, PinVisibilityKey = 0x41 }).Validate());
        (new AppSettings { PinVisibilityHotkeyEnabled = false, PinVisibilityModifiers = 6, PinVisibilityKey = 0x41 }).Validate();
        Assert.Throws<InvalidDataException>(() => (new AppSettings { CaptureKey = 0x7B }).Validate());
        Assert.Throws<InvalidDataException>(() => (new AppSettings { PinRecoverHotkeyEnabled = false, PinRecoverKey = 0x7B }).Validate());
        Assert.Throws<InvalidDataException>(() => (new AppSettings { PinTopmostModifiers = 16 }).Validate());
        Assert.Throws<InvalidDataException>(() => (new AppSettings { HistoryMaxMiB = 10241 }).Validate());
    }

    [Fact]
    public void InvalidSettingsDoNotReplaceValidConfiguration()
    {
        var store = new AppSettingsStore(ConfigPath);
        store.Save(new AppSettings());
        Assert.Throws<InvalidDataException>(() => store.Save(new AppSettings { CaptureKey = 0 }));
        Assert.Null(store.Load().WarningCode);
    }

    public void Dispose()
    {
        // Unique directory created by this test, never a user-selected path.
        string testRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "SnapFusionTests")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(directory).StartsWith(testRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe test cleanup path.");
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
