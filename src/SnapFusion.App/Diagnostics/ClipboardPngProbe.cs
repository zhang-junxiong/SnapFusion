using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;

namespace SnapFusion.App.Diagnostics;

internal static class ClipboardPngProbe
{
    private sealed record Result(string Fixture, int Width, int Height, bool OriginalMatched, int ReferenceBytes,
        int FastBytes, double[] ReferenceMs, double[] FastMs, double ReferenceP95Ms, double FastP95Ms);
    internal static int Run(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "report.json");
        if (File.Exists(path)) throw new IOException("报告已存在。");
        var results = new List<Result>();
        const int width = 2560, height = 1440;
        var pixels = new byte[width * height * 4];
        // Flat background, contrasting text-like edges, many repeated table rows, translucent red/blue swatches.
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                bool grid = (x % 120 == 0 || y % 26 == 0), ink = x % 120 is > 6 and < 58 && y % 26 is > 6 and < 18 && ((x + y) % 7 < 3);
                pixels[i] = grid ? (byte)160 : ink ? (byte)68 : (byte)248;
                pixels[i+1] = grid ? (byte)160 : ink ? (byte)48 : (byte)249;
                pixels[i+2] = grid ? (byte)160 : ink ? (byte)36 : (byte)244;
                pixels[i+3] = (byte)(y < 2 ? x % 256 : 255);
            }
        var screenshot = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        screenshot.Freeze(); results.Add(Test("synthetic-table-and-alpha", screenshot));
        string stock = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Web\Screen\img100.jpg");
        if (File.Exists(stock)) results.Add(Test("windows-stock-screen-img100", ImageTransfer.LoadFile(stock)));
        File.WriteAllText(path, JsonSerializer.Serialize(new { scope = "Standalone encoding only; 30 alternating pairs per fixture; bytes and full decoder pixel equality with the original. Optional Windows stock image only; no personal photos or screenshots are read.", results },
            new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        return results.All(r => r.OriginalMatched) ? 0 : 1;
    }

    private static Result Test(string name, BitmapSource fixture)
    {
        var baseline = ImageTransfer.EncodePng(fixture);
        var fast = ClipboardPngEncoder.Encode(fixture, CancellationToken.None);
        var expected = Hash(fixture);
        bool matched = Hash(Decode(baseline)).SequenceEqual(expected) && Hash(Decode(fast)).SequenceEqual(expected);
        var r = new double[30]; var f = new double[30];
        for (int i = 0; i < 30; i++)
        {
            if ((i & 1) == 0) { r[i] = Time(false); f[i] = Time(true); }
            else { f[i] = Time(true); r[i] = Time(false); }
        }
        return new(name, fixture.PixelWidth, fixture.PixelHeight, matched, baseline.Length, fast.Length, r, f,
            DesktopTimingProbe.Percentile(r, .95), DesktopTimingProbe.Percentile(f, .95));

        double Time(bool useFast)
        {
            long t = Stopwatch.GetTimestamp();
            var bytes = useFast ? ClipboardPngEncoder.Encode(fixture, CancellationToken.None) : ImageTransfer.EncodePng(fixture);
            double ms = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            GC.KeepAlive(bytes); return ms;
        }
    }

    private static BitmapSource Decode(byte[] png)
    {
        using var stream = new MemoryStream(png);
        return new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
    }

    private static byte[] Hash(BitmapSource image)
    {
        BitmapSource bgra = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var raw = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
        bgra.CopyPixels(raw, bgra.PixelWidth * 4, 0);
        return SHA256.HashData(raw);
    }
}
