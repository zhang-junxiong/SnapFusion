using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;

namespace SnapFusion.ClipboardAcceptance;

/// <summary>Explicit interactive acceptance bridge. Never run as part of unattended tests.</summary>
internal static class Program
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly TimeSpan Budget = TimeSpan.FromMinutes(20);
    private static int result = 2;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 5 && args[0] == "--clipboard-latency-reader")
            return ClipboardLatencyProbe.ReaderMain(args[1], args[2], int.Parse(args[3]), args[4]);
        if (args.Length == 4 && args[0] == "--manual-clipboard-lease")
            return ManualClipboardLease.RunMain(args[1], args[2], args[3]);
        if (args.Length != 2 || args[0] is not ("--interactive-owned-fixture" or "--capture-clipboard-latency")) return 2;
        string output = Path.GetFullPath(args[1]);
        if (Directory.Exists(output) || File.Exists(output)) return 2;
        Directory.CreateDirectory(output);
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        dispatcher.BeginInvoke(new Action(async () =>
        {
            try { result = args[0] == "--capture-clipboard-latency" ? await ClipboardLatencyProbe.RunAsync(output) : await RunAsync(output); }
            catch (Exception error) { Write(output, "bridge-error.json", new { type = error.GetType().Name, code = SafeError(error) }); }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
        }));
        Dispatcher.Run();
        return result;
    }

    private static async Task<int> RunAsync(string output)
    {
        using var owner = new HwndSource(new HwndSourceParameters("SnapFusion Clipboard Acceptance " + Guid.NewGuid().ToString("N"))
        { Width = 1, Height = 1, WindowStyle = 0, ParentWindow = new nint(-3) });
        using var original = NativeClipboard.Snapshot(owner.Handle);
        uint originalSequence = original.CapturedSequence;
        uint? ownedSequence = null;
        bool restored = false, interrupted = false, copied = false, bitmapOnly = false, paintPixelsMatch = false;
        string? failure = null;
        byte[] pixels = FixturePixels();
        var fixture = BitmapSource.Create(256, 128, 96, 96, PixelFormats.Bgra32, null, pixels, 256 * 4); fixture.Freeze();
        byte[] png = ImageTransfer.EncodePng(fixture);
        File.WriteAllBytes(Path.Combine(output, "fixture.png"), png);
        File.WriteAllText(Path.Combine(output, "paste.html"), BrowserPage);
        var started = Stopwatch.StartNew();
        Write(output, "state.json", new
        {
            stage = "prepared", pid = Environment.ProcessId, hwnd = owner.Handle.ToInt64(),
            productAssembly = typeof(ImageTransfer).Assembly.Location,
            productAssemblySha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(ImageTransfer).Assembly.Location))),
            originalFormatCount = original.Entries.Count, originalSequence,
            command = "Create PUBLISH to call production ImageTransfer.CopyAsync. Then use your owned browser/paint windows; create BITMAP for bitmap-only fallback and RESTORE to finish."
        });
        try
        {
            await UntilFile("PUBLISH");
            if (NativeClipboard.Sequence != originalSequence) throw new InvalidOperationException("CLIPBOARD_CHANGED_BEFORE_COPY");
            // Uses the actual product transport, including PNG + bitmap. The orchestrator
            // exclusively reserves this short interactive clipboard interval.
            try { await ImageTransfer.CopyAsync(fixture); }
            finally { if (NativeClipboard.TryGetOwnedSequence(owner.Handle, out uint copiedSequence)) ownedSequence = copiedSequence; }
            bool stillOwned = false;
            try
            {
                copied = Clipboard.GetData("PNG") is MemoryStream stream && Matches(ImageTransfer.LoadPng(stream.ToArray()), pixels)
                    && Clipboard.GetImage() is BitmapSource bitmap && Matches(bitmap, pixels);
            }
            finally
            {
                stillOwned = NativeClipboard.TryGetOwnedSequence(owner.Handle, out uint verifiedSequence);
                if (stillOwned) ownedSequence = verifiedSequence;
            }
            // OLE or format synthesis can update the sequence while rendering our payload.
            if (!copied || !stillOwned) throw new InvalidOperationException("PRODUCT_CLIPBOARD_PAYLOAD_NOT_OWNED");
            Write(output, "state.json", new { stage = "full-formats", pid = Environment.ProcessId, sequence = ownedSequence, pngAndBitmapPixelsMatch = copied });
            while (!File.Exists(Path.Combine(output, "RESTORE")))
            {
                if (started.Elapsed > Budget) throw new TimeoutException("INTERACTIVE_BUDGET_EXCEEDED");
                if (File.Exists(Path.Combine(output, "BITMAP")) && !bitmapOnly)
                {
                    if (NativeClipboard.Sequence != ownedSequence) throw new InvalidOperationException("CLIPBOARD_CHANGED_BEFORE_BITMAP");
                    // Preserve the product's rendered native bitmap formats and remove only
                    // our own PNG/other formats, so Paint must use the bitmap fallback path.
                    using var rendered = NativeClipboard.Snapshot(owner.Handle, new uint[] { 2, 8, 17 });
                    if (rendered.CapturedSequence != ownedSequence) throw new InvalidOperationException("CLIPBOARD_CHANGED_DURING_BITMAP_SNAPSHOT");
                    if (rendered.Entries.Count == 0) throw new InvalidOperationException("NO_PRODUCT_BITMAP_FORMAT");
                    try { rendered.Publish(owner.Handle, ownedSequence.Value); }
                    finally { if (NativeClipboard.TryGetOwnedSequence(owner.Handle, out uint bitmapSequence)) ownedSequence = bitmapSequence; }
                    bitmapOnly = true;
                    Write(output, "state.json", new { stage = "bitmap-only", pid = Environment.ProcessId, sequence = ownedSequence, nativeFormats = rendered.Entries.Select(e => e.Format).ToArray() });
                }
                await Task.Delay(100);
            }
        }
        catch (Exception error) { failure = SafeError(error); }
        finally
        {
            if (ownedSequence is uint owned)
            {
                if (NativeClipboard.TryGetOwnedSequence(owner.Handle, out uint currentSequence) && currentSequence == owned)
                {
                    // Retain the in-memory original if a transient allocation/clipboard
                    // failure interrupts restoration; retry while we still own the data.
                    for (int attempt = 0; attempt < 5 && !restored; attempt++)
                    {
                        try
                        {
                            original.Publish(owner.Handle, owned);
                            using var after = NativeClipboard.Snapshot(owner.Handle);
                            restored = original.SameData(after);
                            if (!restored) failure ??= "RESTORED_FORMAT_DATA_MISMATCH";
                        }
                        catch (Exception error) { failure ??= SafeError(error); }
                        if (restored) break;
                        if (!NativeClipboard.TryGetOwnedSequence(owner.Handle, out uint retrySequence)) { interrupted = true; break; }
                        owned = retrySequence;
                        await Task.Delay(100);
                    }
                }
                else interrupted = true; // New user clipboard content wins; never overwrite it.
            }
            else restored = NativeClipboard.Sequence == originalSequence;
            try
            {
                paintPixelsMatch = File.Exists(Path.Combine(output, "paint-pasted.png"))
                    && Matches(ImageTransfer.LoadFile(Path.Combine(output, "paint-pasted.png")), pixels);
            }
            catch (Exception) { failure ??= "PAINT_OUTPUT_DECODE_FAILED"; }
            Write(output, "report.json", new
            {
                copied, bitmapOnly, paintPixelsMatch, originalClipboardRestored = restored,
                newerClipboardPreserved = interrupted, originalFormatCount = original.Entries.Count, failure,
                externalBrowserEvidenceRequired = true,
                scope = "This bridge verifies product clipboard data and restoration. Browser paste requires the paste.html PASS result; Paint paste requires saving the owned result as paint-pasted.png. No user clipboard contents were written to disk."
            });
        }
        return copied && bitmapOnly && paintPixelsMatch && restored && failure is null ? 0 : 1;

        async Task UntilFile(string name)
        {
            while (!File.Exists(Path.Combine(output, name)))
            {
                if (started.Elapsed > Budget) throw new TimeoutException("INTERACTIVE_BUDGET_EXCEEDED");
                await Task.Delay(100);
            }
        }
    }

    private static byte[] FixturePixels()
    {
        var pixels = new byte[256 * 128 * 4];
        for (int y = 0; y < 128; y++) for (int x = 0; x < 256; x++)
        {
            int i = (y * 256 + x) * 4;
            pixels[i] = (byte)((x * 3 + y * 7) & 255);
            pixels[i + 1] = (byte)((x * 11 + y * 5) & 255);
            pixels[i + 2] = (byte)((x * 13 + y * 17) & 255);
            pixels[i + 3] = 255;
        }
        return pixels;
    }

    private static bool Matches(BitmapSource image, byte[] expected)
    {
        if (image.PixelWidth != 256 || image.PixelHeight != 128) return false;
        var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        byte[] actual = new byte[expected.Length]; bgra.CopyPixels(actual, 256 * 4, 0);
        return actual.AsSpan().SequenceEqual(expected);
    }

    private static string SafeError(Exception error) => error is InvalidOperationException or TimeoutException ? error.Message : error.GetType().Name;
    private static void Write(string directory, string file, object report)
    {
        string temporary = Path.Combine(directory, file + ".tmp"), destination = Path.Combine(directory, file);
        File.WriteAllText(temporary, JsonSerializer.Serialize(report, Json)); File.Move(temporary, destination, true);
    }

    private const string BrowserPage = """
<!doctype html><meta charset="utf-8"><title>SnapFusion owned PNG paste acceptance</title>
<style>body{font:18px system-ui;padding:32px;background:#f4f6fa;color:#172033}main{max-width:850px;margin:auto;background:white;padding:32px;border-radius:18px}button{font:inherit;padding:14px}canvas{display:block;margin-top:20px;image-rendering:pixelated;width:512px;height:256px}pre{white-space:pre-wrap}</style>
<main><h1>PNG 粘贴验收</h1><p>在此自有页面按 Ctrl+V。只检查本次生成的 256 × 128 测试图。</p><button id="target">点击此处后粘贴</button><pre id="result">WAITING</pre><canvas id="canvas" width="256" height="128"></canvas></main>
<script>
document.addEventListener('paste',async event=>{
 event.preventDefault();const files=[...event.clipboardData.files], types=[...event.clipboardData.types];
 const f=files.find(x=>x.type==='image/png'); if(!f){result.textContent=JSON.stringify({pass:false,types,fileTypes:files.map(x=>x.type),reason:'PNG file missing'},null,2);return;}
 const bitmap=await createImageBitmap(f),ctx=canvas.getContext('2d',{willReadFrequently:true});ctx.clearRect(0,0,256,128);ctx.drawImage(bitmap,0,0);
 const p=ctx.getImageData(0,0,256,128).data;let mismatches=0;
 for(let y=0;y<128;y++)for(let x=0;x<256;x++){let i=(y*256+x)*4;if(p[i]!==((x*13+y*17)&255)||p[i+1]!==((x*11+y*5)&255)||p[i+2]!==((x*3+y*7)&255)||p[i+3]!==255)mismatches++;}
 const pass=bitmap.width===256&&bitmap.height===128&&mismatches===0;
 result.textContent=JSON.stringify({pass,route:'native clipboard paste event -> image/png -> canvas pixels',types,mime:f.type,width:bitmap.width,height:bitmap.height,mismatches,userAgent:navigator.userAgent,at:new Date().toISOString()},null,2);
 document.title=pass?'PASS · SnapFusion PNG paste':'FAIL · SnapFusion PNG paste';bitmap.close();
});
</script>
""";
}
