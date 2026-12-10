using System.Text.Json;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Unit;

public sealed class UpdateShortcutSettingsTests
{
    [Fact]
    public void ExistingProfileKeepsItsBindingAndNewGlobalActionsRemainOptIn()
    {
        var migrated = JsonSerializer.Deserialize<AppSettings>(
            """{"SchemaVersion":2,"CaptureModifiers":3,"CaptureKey":75,"Theme":"Dark"}""")!;
        migrated.Validate();
        Assert.Equal(75u, migrated.CaptureKey);
        Assert.Equal("Dark", migrated.Theme);
        Assert.Null(migrated.TrayCapture);
        Assert.False(migrated.QuickCopyHotkeyEnabled);
        Assert.False(migrated.ClipboardPinHotkeyEnabled);
        Assert.False(migrated.HistoryOcrIndexEnabled);
    }

    [Fact]
    public void NewActionsParticipateInHotkeyConflictChecks()
    {
        var settings = new AppSettings { QuickCopyHotkeyEnabled = true, ClipboardPinHotkeyEnabled = true };
        settings.Validate();
        var clash = settings with { ClipboardPinModifiers = settings.QuickCopyModifiers, ClipboardPinKey = settings.QuickCopyKey };
        Assert.Throws<InvalidDataException>(clash.Validate);
    }
}
