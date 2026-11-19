using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SnapFusion.Tests.Integration;

/// <summary>Owns one otherwise free hotkey in a separate test process; never sends keyboard input.</summary>
internal sealed class HotkeyConflictFixture : IAsyncDisposable
{
    private readonly Process process;
    internal uint Key { get; private set; }
    private HotkeyConflictFixture(Process process) => this.process = process;

    [ModuleInitializer]
    internal static void Initialize()
    {
        if (!Environment.GetCommandLineArgs().Contains("--owned-hotkey-conflict-fixture")) return;
        try { Run(); Environment.Exit(0); }
        catch (Exception error) { Console.Error.WriteLine(error.GetType().Name + ":" + error.HResult.ToString("X8")); Environment.Exit(2); }
    }

    private static void Run()
    {
        uint key = Enumerable.Range(0x7C, 12).Select(value => (uint)value)
            .FirstOrDefault(value => RegisterHotKey(0, 1, 7 | 0x4000, value));
        try
        {
            Console.WriteLine(JsonSerializer.Serialize(new { key, pid = Environment.ProcessId }));
            Console.Out.Flush();
            // Native register/unregister both stay on this thread. A lost parent cannot leave a permanent reservation.
            if (key != 0) Task.Run(Console.ReadLine).Wait(TimeSpan.FromSeconds(20));
        }
        finally { if (key != 0 && !UnregisterHotKey(0, 1)) throw new System.ComponentModel.Win32Exception(); }
    }

    internal static async Task<HotkeyConflictFixture> StartAsync()
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SnapFusion.Tests.Integration.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("--owned-hotkey-conflict-fixture");
        var fixture = new HotkeyConflictFixture(Process.Start(start) ?? throw new InvalidOperationException("Owned hotkey fixture did not start."));
        try
        {
            string? line = await fixture.process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).AsTask()
                .WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);
            Assert.NotNull(line);
            using var json = JsonDocument.Parse(line);
            Assert.Equal(fixture.process.Id, json.RootElement.GetProperty("pid").GetInt32());
            fixture.Key = json.RootElement.GetProperty("key").GetUInt32();
            if (fixture.Key == 0) Assert.Skip("No unoccupied Ctrl+Alt+Shift+F13–F24 combination; existing hotkeys were not changed.");
            Assert.False(fixture.process.HasExited);
            return fixture;
        }
        catch { await fixture.DisposeAsync(); throw; }
    }

    internal async Task ReleaseAsync()
    {
        Assert.False(process.HasExited);
        await process.StandardInput.WriteLineAsync("release");
        await process.StandardInput.FlushAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.Equal(0, process.ExitCode);
    }

    public async ValueTask DisposeAsync()
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
        }
        process.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint window, int id);
}
