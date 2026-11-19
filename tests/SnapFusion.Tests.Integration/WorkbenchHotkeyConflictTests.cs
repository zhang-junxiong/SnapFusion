using System.IO;
using System.Windows.Controls;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task ExternalHotkeyConflictRollsBackSwapsAndAllowsRetryAfterOwnerExits(int conflictingAction)
    {
        await OnSta(async () =>
        {
            WriteIsolatedSettings();
            var reservations = new List<(uint Key, HotkeyService Service)>();
            WorkbenchWindow? window = null;
            try
            {
                foreach (uint key in Enumerable.Range(0x7C, 12).Select(value => (uint)value))
                {
                    var service = new HotkeyService();
                    if (service.TrySet(new Hotkey(7, key))) reservations.Add((key, service));
                    else service.Dispose();
                    if (reservations.Count == 4) break;
                }
                if (reservations.Count != 4) Assert.Skip("Four unoccupied test combinations are unavailable; existing hotkeys were not changed.");
                // The external owner chooses a fifth free combination while the original four remain reserved.
                await using var external = await HotkeyConflictFixture.StartAsync();
                uint[] keys = reservations.Select(item => item.Key).ToArray();
                foreach (var item in reservations) Assert.True(item.Service.TrySet(null));
                window = new WorkbenchWindow(false, directory) { ShowActivated = false };
                await ShowReadyAsync(window);
                var original = window.CurrentSettings with
                {
                    CaptureHotkeyEnabled = true, CaptureModifiers = 7, CaptureKey = keys[0],
                    PinVisibilityHotkeyEnabled = true, PinVisibilityModifiers = 7, PinVisibilityKey = keys[1],
                    PinTopmostHotkeyEnabled = true, PinTopmostModifiers = 7, PinTopmostKey = keys[2],
                    PinRecoverHotkeyEnabled = true, PinRecoverModifiers = 7, PinRecoverKey = keys[3]
                };
                Assert.Null(await window.ApplySettingsAsync(original));
                uint[] replacement = [keys[1], keys[2], keys[3], keys[0]];
                uint releasedKey = replacement[conflictingAction];
                replacement[conflictingAction] = external.Key;
                var changed = original with
                {
                    CaptureKey = replacement[0], PinVisibilityKey = replacement[1],
                    PinTopmostKey = replacement[2], PinRecoverKey = replacement[3]
                };
                string? error = await window.ApplySettingsAsync(changed);
                Assert.NotNull(error);
                Assert.Contains("已保留此前配置", error);
                Assert.Contains("热键占用", error);
                Assert.DoesNotContain("未能恢复", error);
                Assert.Equal(original, window.CurrentSettings);
                Assert.Equal(original, new AppSettingsStore(Path.Combine(directory, "config.json")).Load().Settings);
                foreach (uint key in keys) AssertRegistrationIsOwned(key);
                AssertRegistrationIsOwned(external.Key);

                await external.ReleaseAsync();
                Assert.Null(await window.ApplySettingsAsync(changed));
                Assert.Equal(changed, window.CurrentSettings);
                Assert.Equal(changed, new AppSettingsStore(Path.Combine(directory, "config.json")).Load().Settings);
                foreach (uint key in replacement) AssertRegistrationIsOwned(key);
                using var probe = new HotkeyService();
                Assert.True(probe.TrySet(new Hotkey(7, releasedKey)));
                Assert.True(probe.TrySet(null));
                await window.CloseSessionAsync();
                foreach (uint key in replacement)
                {
                    Assert.True(probe.TrySet(new Hotkey(7, key)));
                    Assert.True(probe.TrySet(null));
                }
            }
            finally
            {
                if (window is not null) await window.CloseSessionAsync();
                foreach (var item in reservations) item.Service.Dispose();
            }
        });
    }

    [Fact]
    public async Task StartupReportsExternalCaptureHotkeyConflictAndCanRegisterAfterRelease()
    {
        await OnSta(async () =>
        {
            WriteIsolatedSettings();
            await using var external = await HotkeyConflictFixture.StartAsync();
            var store = new AppSettingsStore(Path.Combine(directory, "config.json"));
            var desired = store.Load().Settings with { CaptureHotkeyEnabled = true, CaptureModifiers = 7, CaptureKey = external.Key };
            store.Save(desired);
            var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
            try
            {
                await ShowReadyAsync(window);
                Assert.Contains("截图热键已被占用", ExitField<TextBlock>(window, "status").Text);
                Assert.True(ExitField<Border>(window, "hotkeyBanner").IsVisible);
                ExitField<TextBlock>(window, "status").Text = "另一项操作已完成。";
                Assert.True(ExitField<Border>(window, "hotkeyBanner").IsVisible);
                Assert.Contains("截图快捷键不可用", ExitField<TextBlock>(window, "hotkeyWarning").Text);
                Assert.True(Descendants<Button>(window).Single(button => Equals(button.Content, "更换快捷键")).IsEnabled);
                Assert.Null(ExitField<HotkeyService>(window, "hotkeys").Current);
                Assert.Equal(desired, store.Load().Settings);
                Assert.True(Descendants<Button>(window).Single(button => Equals(button.Content, "区域 / 窗口截图")).IsEnabled);
                await external.ReleaseAsync();
                Assert.Null(await window.ApplySettingsAsync(desired));
                Assert.Equal(new Hotkey(7, external.Key), ExitField<HotkeyService>(window, "hotkeys").Current);
                Assert.False(ExitField<Border>(window, "hotkeyBanner").IsVisible);
                AssertRegistrationIsOwned(external.Key);
            }
            finally { await window.CloseSessionAsync(); }
            using var probe = new HotkeyService();
            Assert.True(probe.TrySet(new Hotkey(7, external.Key)));
        });
    }
}
