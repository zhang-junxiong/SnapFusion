using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Unit;

public sealed class WindowShadowConfigurationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "SnapFusionTests", Guid.NewGuid().ToString("N"));
    private string ConfigPath => Path.Combine(directory, "config.json");

    [Fact]
    public void FourDifferentMarginsRoundTripWithoutChangingOtherCapturePreferences()
    {
        var expected = new AppSettings { WindowShadowLeft = 3, WindowShadowTop = 11, WindowShadowRight = 127, WindowShadowBottom = 512,
            IncludeWindowBorders = true, CaptureAspectWidth = 16, CaptureAspectHeight = 9 };
        var store = new AppSettingsStore(ConfigPath); store.Save(expected);
        Assert.Equal(expected, store.Load().Settings);
    }

    [Theory]
    [InlineData("{\"schemaVersion\":2}")]
    [InlineData("{\"schemaVersion\":1,\"windowShadowLeft\":99,\"windowShadowTop\":99,\"windowShadowRight\":99,\"windowShadowBottom\":99}")]
    public void OldConfigurationsDoNotEnableNewShadowMargins(string json)
    {
        Directory.CreateDirectory(directory); File.WriteAllText(ConfigPath, json);
        var value = new AppSettingsStore(ConfigPath).Load().Settings;
        Assert.Equal(0, value.WindowShadowLeft); Assert.Equal(0, value.WindowShadowTop);
        Assert.Equal(0, value.WindowShadowRight); Assert.Equal(0, value.WindowShadowBottom);
    }

    [Theory]
    [InlineData(-1, 0, 0, 0)]
    [InlineData(0, 513, 0, 0)]
    [InlineData(0, 0, -1, 0)]
    [InlineData(0, 0, 0, 513)]
    public void InvalidEdgeCannotReplaceAValidSettingsFile(int left, int top, int right, int bottom)
    {
        var store = new AppSettingsStore(ConfigPath); store.Save(new());
        byte[] original = File.ReadAllBytes(ConfigPath);
        Assert.Throws<InvalidDataException>(() => store.Save(new AppSettings
        { WindowShadowLeft = left, WindowShadowTop = top, WindowShadowRight = right, WindowShadowBottom = bottom }));
        Assert.Equal(original, File.ReadAllBytes(ConfigPath));
    }

    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
