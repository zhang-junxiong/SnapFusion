using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Automation;
using SnapFusion.Infrastructure;

namespace SnapFusion.StartupProbe;

/// <summary>Explicit opt-in only: runs the unmodified normal application against a newly owned default profile.</summary>
internal static partial class Program
{
    private static string? probeEvidenceDirectory;
    private static async Task<int> Main(string[] args)
    {
        string[] options = args.Skip(2).ToArray();
        if (args.Length < 2 || options.Any(option => option is not ("--simulate-crash" or "--pin-recovery" or "--file-output" or "--pin-topmost" or "--pin-opacity")) || options.Distinct().Count() != options.Length)
        {
            Console.Error.WriteLine("StartupProbe:arguments:INVALID_ARGUMENTS");
            return 2;
        }
        try { return await RunAsync(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), options.Contains("--simulate-crash"), options.Contains("--pin-recovery"), options.Contains("--file-output"), options.Contains("--pin-topmost"), options.Contains("--pin-opacity")); }
        catch (Exception error)
        {
            // Only our fixed preflight codes may be printed: OS exception messages can contain private paths.
            string code = error.Message switch
            {
                "NORMAL_EXECUTABLE" or "DEFAULT_PROFILE_ALREADY_EXISTS" or "NORMAL_INSTANCE_ALREADY_EXISTS" or
                    "OUTPUT_NOT_EMPTY" or "OUTPUT_REPARSE_POINT" or "PROFILE_DESTINATION" => error.Message,
                _ => "UNHANDLED_FAILURE"
            };
            string stage = code == "UNHANDLED_FAILURE" ? "initialization-or-finalization" : "preflight";
            Console.Error.WriteLine("StartupProbe:" + stage + ":" + code + ":" + error.GetType().Name + ":" + error.HResult.ToString("X8"));
            return 2;
        }
    }

    private static async Task<int> RunAsync(string executable, string output, bool simulateCrash, bool pinRecovery, bool fileOutput, bool pinTopmost, bool pinOpacity)
    {
        string profile = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnapFusion"));
        if (!File.Exists(executable) || Path.GetFileName(executable) != "SnapFusion.exe") throw new IOException("NORMAL_EXECUTABLE");
        if (Directory.Exists(profile) || File.Exists(profile)) throw new IOException("DEFAULT_PROFILE_ALREADY_EXISTS");
        if (HasLiveInstanceOwner()) throw new IOException("NORMAL_INSTANCE_ALREADY_EXISTS");
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any()) throw new IOException("OUTPUT_NOT_EMPTY");
        Directory.CreateDirectory(output);
        if ((File.GetAttributes(output) & FileAttributes.ReparsePoint) != 0) throw new IOException("OUTPUT_REPARSE_POINT");
        probeEvidenceDirectory = output;
        string ownership = Guid.NewGuid().ToString("N"), marker = Path.Combine(profile, ".owned-normal-startup-probe");
        // A same-volume rename is atomic: a concurrently created real profile makes the rename fail without overwriting it.
        string retained = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(profile)!, "SnapFusion.NormalStartupProbe." + ownership));
        if (!string.Equals(Path.GetDirectoryName(retained), Path.GetDirectoryName(profile), StringComparison.OrdinalIgnoreCase))
            throw new IOException("PROFILE_DESTINATION");
        var settings = new AppSettings
        {
            CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
            PinRecoverHotkeyEnabled = false, StartupEnabled = false, RestorePins = pinRecovery, HistoryEnabled = false, SensitiveMode = !pinRecovery
        };
        byte[] configuration = [];
        var processes = new ConcurrentBag<Process>();
        var expectedCrashIds = new HashSet<int>();
        var checks = new Dictionary<string, bool>();
        var launches = new List<object>();
        string? failure = null; bool archived = false, retainedCrashMutexHandle = false; int timedOut = 0;
        using var watchdog = new Timer(_ =>
        {
            Interlocked.Exchange(ref timedOut, 1);
            foreach (var process in processes)
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }, null, TimeSpan.FromSeconds(90), Timeout.InfiniteTimeSpan);
        try
        {
            Directory.CreateDirectory(retained);
            await File.WriteAllTextAsync(Path.Combine(retained, Path.GetFileName(marker)), ownership);
            new AppSettingsStore(Path.Combine(retained, "config.json")).Save(settings);
            configuration = await File.ReadAllBytesAsync(Path.Combine(retained, "config.json"));
            Directory.Move(retained, profile);
            var primary = Launch("first-primary");
            nint window = await WaitWindow(primary);
            await Until(() => File.Exists(Path.Combine(profile, "session.running")), "SESSION_START_MARKER");
            Check("normal-primary-window-visible", IsWindowVisible(window));
            Check("normal-primary-owns-instance-mutex", HasLiveInstanceOwner());

            PostMessage(window, 0x0010, 0, 0); // Normal title-bar close should hide to the registered tray.
            await Until(() => primary.HasExited || !IsWindowVisible(window), "HIDE_TO_TRAY");
            Check("close-hides-with-process-running", !primary.HasExited && IsWindow(window));
            await Secondary("hidden-relaunch");
            await Until(() => IsWindowVisible(window), "HIDDEN_RESTORE");
            Check("second-launch-restores-same-window", !primary.HasExited && IsWindowVisible(window));

            ShowWindow(window, 6);
            await Until(() => IsIconic(window), "MINIMIZE");
            await Secondary("minimized-relaunch");
            await Until(() => IsWindowVisible(window) && !IsIconic(window), "MINIMIZED_RESTORE");
            Check("second-launch-restores-minimized-window", !primary.HasExited);

            PostMessage(window, 0x0010, 0, 0);
            await Until(() => !IsWindowVisible(window), "HIDE_BEFORE_BURST");
            var burst = Enumerable.Range(0, 3).Select(index => Launch("burst-secondary-" + index)).ToArray();
            await Task.WhenAll(burst.Select(WaitSuccessfulExit));
            await Until(() => IsWindowVisible(window), "BURST_RESTORE");
            Check("three-normal-secondaries-exit-and-primary-survives", !primary.HasExited);

            PinEvidence? savedPin = null;
            PinRaster? expectedPin = null;
            if (pinRecovery || fileOutput || pinTopmost || pinOpacity) await ImportAndPinFixtureAsync(primary, window, output, Check);
            if (fileOutput) await VerifyFileOutputAsync(primary, window, output, Check);
            if (pinTopmost) await VerifyPinTopmostAsync(primary, output, Check);
            if (pinOpacity)
            {
                await VerifyPinOpacityAsync(primary, output, Check);
                expectedPin = await VerifyPinAlphaAsync(primary, window, output, Check);
            }
            await ExitThroughUi(primary, window);
            Check("primary-normal-exit-releases-window", !IsWindow(window));
            Check("primary-normal-exit-removes-session-marker", !File.Exists(Path.Combine(profile, "session.running")));
            Check("primary-normal-exit-releases-mutex", !HasLiveInstanceOwner());
            if (pinRecovery) savedPin = ValidateSnapshot(profile, output, "first-normal-exit", Check, expectedPin);

            var restarted = Launch("new-primary-after-exit");
            nint restartedWindow = await WaitWindow(restarted);
            await Until(() => File.Exists(Path.Combine(profile, "session.running")), "RESTART_SESSION_MARKER");
            Check("normal-restart-creates-new-primary", restarted.Id != primary.Id && IsWindowVisible(restartedWindow));
            if (pinRecovery)
            {
                nint restored = await VerifyRestoredPinAsync(restarted, savedPin!, "normal-restart", Check);
                if (expectedPin is not null) await VerifyRestoredAlphaAsync(restarted, restored, output, "restored-alpha", expectedPin, Check);
            }
            await ExitThroughUi(restarted, restartedWindow);
            Check("restarted-primary-exit-releases-window-and-mutex", !IsWindow(restartedWindow) && !HasLiveInstanceOwner());
            Check("restarted-primary-exit-removes-session-marker", !File.Exists(Path.Combine(profile, "session.running")));
            if (pinRecovery) savedPin = ValidateSnapshot(profile, output, "second-normal-exit", Check, expectedPin);
            if (simulateCrash)
            {
                var victim = Launch("controlled-crash-victim");
                nint victimWindow = await WaitWindow(victim);
                await Until(() => File.Exists(Path.Combine(profile, "session.running")), "CRASH_SESSION_MARKER");
                if (pinRecovery)
                {
                    nint victimPin = await VerifyRestoredPinAsync(victim, savedPin!, "before-crash", Check);
                    var beforeMove = ReadRectangle(victimPin);
                    int targetX = beforeMove.Left == 160 && beforeMove.Top == 160 ? 200 : 160;
                    // Invoke the menu under the unchanged pointer before moving the owned pin.
                    if (expectedPin is not null) await MovePinAsync(victimPin, expectedPin.MenuBounds);
                    await EnablePinPassThroughAsync(victim, victimPin);
                    Check("live-pin-entered-pass-through-before-crash", (GetWindowLongPtr(victimPin, -20).ToInt64() & 0x20) != 0);
                    Check("live-pin-moved-through-native-window-api", SetWindowPos(victimPin, 0, targetX, 160, 0, 0, 0x15));
                    await Until(() => SnapshotHasPosition(profile, targetX, 160), "PERIODIC_PIN_CHECKPOINT", 35);
                    savedPin = ValidateSnapshot(profile, output, "periodic-before-crash", Check, expectedPin);
                    Check("periodic-checkpoint-records-live-pin-position", savedPin.X == targetX && savedPin.Y == 160);
                }
                // Keep an observation handle across the controlled crash and normal relaunch.
                // A surviving object is not a surviving owner; createdNew alone cannot decide this.
                using var retainedCrashMutex = Mutex.OpenExisting("Local\\SnapFusion.App");
                retainedCrashMutexHandle = true;
                expectedCrashIds.Add(victim.Id);
                victim.Kill(entireProcessTree: true);
                await victim.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12));
                Check("controlled-crash-has-nonzero-exit", victim.ExitCode != 0);
                Check("controlled-crash-releases-owned-window", !IsWindow(victimWindow));
                Check("controlled-crash-retains-session-marker", File.Exists(Path.Combine(profile, "session.running")));
                Check("controlled-crash-releases-instance-mutex", !HasLiveInstanceOwner());

                var recovered = Launch("normal-primary-after-controlled-crash");
                nint recoveredWindow = await WaitWindow(recovered);
                var recoveryRoot = AutomationElement.FromHandle(recoveredWindow);
                Check("recovery-ui-belongs-to-new-primary", recoveryRoot.Current.ProcessId == recovered.Id && HasLiveInstanceOwner());
                await Until(() => recoveryRoot.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text))
                    .Cast<AutomationElement>().Any(element => element.Current.Name.Contains("上次退出未完成", StringComparison.Ordinal)), "UNCLEAN_EXIT_NOTICE");
                Check("normal-entry-displays-unclean-exit-notice", true);
                if (pinRecovery)
                {
                    nint restored = await VerifyRestoredPinAsync(recovered, savedPin!, "after-crash", Check);
                    if (expectedPin is not null) await VerifyRestoredAlphaAsync(recovered, restored, output, "recovered-alpha", expectedPin, Check);
                }
                await ExitThroughUi(recovered, recoveredWindow);
                Check("recovered-primary-exits-and-releases-window-and-mutex", !IsWindow(recoveredWindow) && !HasLiveInstanceOwner());
                Check("recovered-primary-clears-session-marker", !File.Exists(Path.Combine(profile, "session.running")));
                if (pinRecovery)
                {
                    var finalPin = ValidateSnapshot(profile, output, "recovered-normal-exit", Check, expectedPin);
                    if (expectedPin is not null) Check("recovered-alpha-save-keeps-restored-position", finalPin.X == savedPin!.X && finalPin.Y == savedPin.Y);
                }
            }
            byte[] finalConfiguration = await File.ReadAllBytesAsync(Path.Combine(profile, "config.json"));
            Check("test-configuration-is-unchanged", configuration.SequenceEqual(finalConfiguration));
            Check("no-timeout-or-unexpected-exit", Volatile.Read(ref timedOut) == 0 && processes.All(process => process.HasExited &&
                (expectedCrashIds.Contains(process.Id) ? process.ExitCode != 0 : process.ExitCode == 0)));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { failure = error.GetType().Name + ":" + error.Message; }
        finally
        {
            watchdog.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            foreach (var process in processes)
            {
                if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            }
            var releaseDeadline = Stopwatch.StartNew();
            while (HasLiveInstanceOwner() && releaseDeadline.Elapsed < TimeSpan.FromSeconds(3)) await Task.Delay(50);
            // Never remove or overwrite an existing profile. Only move the directory carrying our exact ownership token.
            if (Directory.Exists(profile) && File.Exists(marker) && await File.ReadAllTextAsync(marker) == ownership &&
                (File.GetAttributes(profile) & FileAttributes.ReparsePoint) == 0 && !Directory.Exists(retained) && !HasLiveInstanceOwner())
            {
                Directory.Move(profile, retained);
                archived = true;
            }
            else if (Directory.Exists(retained) && File.Exists(Path.Combine(retained, Path.GetFileName(marker))) &&
                await File.ReadAllTextAsync(Path.Combine(retained, Path.GetFileName(marker))) == ownership) archived = true;
            else failure ??= "OWNED_PROFILE_NOT_ARCHIVED";
            var exitCodes = processes.Select(process => new { pid = process.Id, exitCode = process.ExitCode, expectedCrash = expectedCrashIds.Contains(process.Id) }).ToArray();
            await File.WriteAllTextAsync(Path.Combine(output, "report.json"), JsonSerializer.Serialize(new
            {
                executable, exeSha256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(executable))),
                checkedAtUtc = DateTimeOffset.UtcNow, checks, launches, exitCodes, failure, archived,
                retainedProfile = archived ? retained : null, defaultProfileAbsentAfter = !Directory.Exists(profile),
                physicalInputUsed = false, simulateCrash, retainedCrashMutexHandle, pinRecovery, fileOutput, pinTopmost, pinOpacity,
                timedOut = Volatile.Read(ref timedOut) != 0
            }, new JsonSerializerOptions { WriteIndented = true }));
            foreach (var process in processes) process.Dispose();
        }
        return failure is null ? 0 : 1;

        Process Launch(string purpose)
        {
            var process = Process.Start(new ProcessStartInfo(executable)
            { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Path.GetDirectoryName(executable)! })
                ?? throw new InvalidOperationException("NORMAL_START_FAILED");
            processes.Add(process);
            launches.Add(new { purpose, pid = process.Id, startedUtc = process.StartTime.ToUniversalTime(), arguments = Array.Empty<string>() });
            File.WriteAllText(Path.Combine(output, "launches.json"), JsonSerializer.Serialize(launches));
            return process;
        }
        async Task Secondary(string purpose) => await WaitSuccessfulExit(Launch(purpose));
        void Check(string name, bool passed) { checks[name] = passed; if (!passed) throw new InvalidOperationException(name); }
    }

    private static async Task<nint> WaitWindow(Process process)
    {
        nint window = 0;
        await Until(() => { if (process.HasExited) throw new InvalidOperationException("PRIMARY_EXITED_EARLY"); window = OwnedWindows(process).FirstOrDefault(handle => WindowTitle(handle) == "SnapFusion · 截图工作台"); return window != 0 && IsWindowVisible(window); }, "PRIMARY_WINDOW");
        return window;
    }
    private static async Task WaitSuccessfulExit(Process process)
    {
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12));
        if (process.ExitCode != 0) throw new InvalidOperationException("NORMAL_EXIT_CODE:" + process.ExitCode);
    }
    private static async Task ExitThroughUi(Process process, nint window)
    {
        var root = AutomationElement.FromHandle(window);
        if (root.Current.ProcessId != process.Id) throw new InvalidOperationException("UIA_PROCESS_ID");
        var settings = root.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.NameProperty, "偏好设置")))
            ?? throw new InvalidOperationException("SETTINGS_NAVIGATION_MISSING");
        ((InvokePattern)settings.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        AutomationElement? button = null;
        await Until(() =>
        {
            button = root.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.NameProperty, "退出")));
            return button is not null;
        }, "EXIT_BUTTON");
        if (button!.TryGetCurrentPattern(ScrollItemPattern.Pattern, out object scroll)) ((ScrollItemPattern)scroll).ScrollIntoView();
        ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        await WaitSuccessfulExit(process);
    }
    private static bool HasLiveInstanceOwner()
    {
        if (!Mutex.TryOpenExisting("Local\\SnapFusion.App", out var mutex)) return false;
        using (mutex)
        {
            bool acquired = false;
            try
            {
                try { acquired = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                return !acquired;
            }
            finally { if (acquired) mutex.ReleaseMutex(); }
        }
    }
    private static async Task Until(Func<bool> condition, string reason, int timeoutSeconds = 12)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(timeoutSeconds)) throw new TimeoutException(reason);
            await Task.Delay(50);
        }
    }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
}
