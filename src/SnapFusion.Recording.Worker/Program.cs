using System.Runtime.InteropServices;
using System.Threading.Channels;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Recording.Worker;

internal static class Program
{
    [MTAThread]
    private static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) || args.Length != 1) return 2;
        SetProcessDpiAwarenessContext(-4);
        var commands = Channel.CreateBounded<RecordingRequest>(new BoundedChannelOptions(8) { SingleReader = true, SingleWriter = true });
        using var lifetime = new CancellationTokenSource();
        using var commandReady = new AutoResetEvent(false);
        void SignalCommand()
        {
            try { commandReady.Set(); }
            catch (ObjectDisposedException) { } // The owned input task can finish after actor shutdown.
        }
        var input = Console.OpenStandardInput(); var output = Console.OpenStandardOutput();
        _ = Task.Run(async () =>
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    var packet = await WorkerWire.ReadAsync<RecordingRequest>(input, lifetime.Token, 0).ConfigureAwait(false);
                    if (!Enum.IsDefined(packet.Message.Operation)) throw new InvalidDataException("RECORDING_COMMAND");
                    await commands.Writer.WriteAsync(packet.Message, lifetime.Token).ConfigureAwait(false);
                    SignalCommand();
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException or System.Text.Json.JsonException) { }
            finally { commands.Writer.TryComplete(); SignalCommand(); }
        });
        try
        {
            using var engine = new RecordingEngine(Path.GetFullPath(args[0]));
            while (!commands.Reader.Completion.IsCompleted)
            {
                if (commands.Reader.TryRead(out var request))
                {
                    var result = engine.Handle(request);
                    bool takeTrial = request.Operation == RecordingOperation.TakeTrial && result.Success;
                    try
                    {
                        WorkerWire.WriteAsync(output, result, takeTrial ? engine.TrialSamples : ReadOnlyMemory<byte>.Empty, lifetime.Token).GetAwaiter().GetResult();
                    }
                    finally { if (takeTrial) engine.ClearTrial(); }
                    if (request.Operation == RecordingOperation.Shutdown) break;
                }
                // A queued command takes precedence over starting another capture/encode
                // tick. Durable work already inside Tick still completes before its ack.
                if (commands.Reader.TryPeek(out _)) continue;
                engine.Tick();
                // Keep the existing idle cadence, but a newly arrived Pause must not
                // wait for the OS's potentially coarser Sleep(2) interval to expire.
                commandReady.WaitOne(2);
            }
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return 1; }
        finally { lifetime.Cancel(); }
    }
    [DllImport("user32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(nint context);
}
