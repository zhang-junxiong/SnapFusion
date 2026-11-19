using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;

namespace SnapFusion.ClipboardAcceptance;

internal static partial class ClipboardLatencyProbe
{
    internal static int ReaderMain(string pipeName, string fixturePath, int publisherProcess, string nonce)
    {
        if (publisherProcess <= 0 || nonce.Length != 32 || pipeName != "SnapFusion.ClipboardLatency." + nonce) return 2;
        int exitCode = 2;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        dispatcher.BeginInvoke(new Action(async () =>
        {
            try { exitCode = await ReadLoopAsync(pipeName, fixturePath, publisherProcess, nonce); }
            catch (Exception) { exitCode = 2; }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
        }));
        Dispatcher.Run();
        return exitCode;
    }

    private static async Task<int> ReadLoopAsync(string pipeName, string fixturePath, int publisherProcess, string nonce)
    {
        using var owner = new HwndSource(new HwndSourceParameters("SnapFusion Native Clipboard Reader " + nonce)
        { Width = 1, Height = 1, WindowStyle = 0, ParentWindow = -3 });
        byte[] expected = File.ReadAllBytes(fixturePath);
        if (expected.Length != Width * Height * 4) throw new InvalidOperationException("READER_FIXTURE_DIMENSIONS");
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(15000);
        using var input = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
        using var output = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
        await output.WriteLineAsync(JsonSerializer.Serialize(new Ready(nonce, Environment.ProcessId)));
        for (int index = 0; ; index++)
        {
            string? line = await input.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
            if (line == "STOP") return index == SampleCount ? 0 : 1;
            if (line is null || line.Length > 4096 || index >= SampleCount) return 2;
            ReadRequest? request = JsonSerializer.Deserialize<ReadRequest>(line);
            if (request is null || request.Index != index || request.Token != nonce + ":" + index) return 2;
            long started = Stopwatch.GetTimestamp(), completed = 0;
            bool pngMatches = false, bitmapMatches = false, passed = false;
            string? failure = null;
            uint sequence = 0;
            try
            {
                uint pngFormat = NativeClipboard.PngFormat;
                if (pngFormat == 0) throw new InvalidOperationException("PNG_NATIVE_FORMAT_UNAVAILABLE");
                // Owner PID and exact requested sequence are checked while OpenClipboard
                // is held, before GetClipboardData or any data rendering can occur. An
                // unrelated newer user copy is therefore never read into this snapshot.
                using var native = NativeClipboard.Snapshot(owner.Handle, [pngFormat, 2], publisherProcess, request.Sequence);
                sequence = native.CapturedSequence;
                if (sequence != request.Sequence) throw new InvalidOperationException("CLIPBOARD_SEQUENCE_CHANGED_DURING_READ");
                var png = native.Entries.Single(item => item.Format == pngFormat);
                var bitmap = native.Entries.Single(item => item.Format == 2);
                pngMatches = MatchesPixels(ImageTransfer.LoadPng(png.Bytes), expected);
                var pixels = Imaging.CreateBitmapSourceFromHBitmap(bitmap.Bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bitmapMatches = MatchesPixels(pixels, expected);
                passed = pngMatches && bitmapMatches;
                completed = Stopwatch.GetTimestamp(); // First complete, independently validated paste result.
            }
            catch (Exception error) { failure = SafeFailure(error); completed = Stopwatch.GetTimestamp(); }
            await output.WriteLineAsync(JsonSerializer.Serialize(new ReadResult(index, request.Token, Environment.ProcessId,
                sequence, started, completed, pngMatches, bitmapMatches, passed, failure)));
            if (!passed) return 1;
        }
    }

    private static bool MatchesPixels(BitmapSource source, byte[] expected)
    {
        if (source.PixelWidth != Width || source.PixelHeight != Height) return false;
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        byte[] actual = new byte[expected.Length]; converted.CopyPixels(actual, Width * 4, 0);
        return actual.AsSpan().SequenceEqual(expected);
    }
}
