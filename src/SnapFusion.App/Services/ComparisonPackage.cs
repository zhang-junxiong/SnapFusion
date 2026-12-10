using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Compare;

namespace SnapFusion.App.Services;

internal sealed record ComparisonPackage(BitmapSource Before, BitmapSource After, BitmapSource Difference)
{
    internal Task SaveAsync(string destination, string notes, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(destination) || !string.Equals(Path.GetExtension(destination), ".zip", StringComparison.OrdinalIgnoreCase) ||
            notes.Length > BugAttachmentExport.MaximumNoteCharacters)
            throw new ArgumentException("COMPARE_PACKAGE");
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true))
                {
                    void AddImage(string name, BitmapSource image)
                    {
                        token.ThrowIfCancellationRequested();
                        ImageRegistration.ValidateInput(image.PixelWidth, image.PixelHeight, checked(image.PixelWidth * image.PixelHeight * 4));
                        byte[] data = ImageTransfer.EncodePng(image);
                        try
                        {
                            token.ThrowIfCancellationRequested();
                            using var entry = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
                            entry.Write(data);
                        }
                        finally { CryptographicOperations.ZeroMemory(data); }
                    }
                    AddImage("before.png", Before);
                    AddImage("after.png", After);
                    AddImage("difference.png", Difference);
                    using var writer = new StreamWriter(archive.CreateEntry("notes.txt").Open(), new UTF8Encoding(false, true));
                    writer.Write(notes);
                }
                output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }, token);

    internal static BitmapSource LabelPair(BitmapSource before, BitmapSource after, ComparisonOptions options)
    {
        var layout = ImageRegistration.Resolve(before.PixelWidth, before.PixelHeight, after.PixelWidth, after.PixelHeight,
            options with { Mode = ComparisonMode.Difference });
        const int header = 32;
        double scale = 1;
        int pane, height;
        while (true)
        {
            pane = Math.Max(128, (int)Math.Ceiling(layout.Width * scale));
            height = header + (int)Math.Ceiling(layout.Height * scale);
            if (2 * pane <= 16384 && height <= 16384 && 2L * pane * height <= ImageRegistration.MaximumInputPixels) break;
            scale *= .9;
        }
        var visual = new DrawingVisual();
        using (var draw = visual.RenderOpen())
        {
            draw.DrawRectangle(Brushes.White, null, new Rect(0, 0, 2 * pane, height));
            draw.DrawRectangle(Brushes.MidnightBlue, null, new Rect(0, 0, 2 * pane, header));
            double inset = (pane - layout.Width * scale) / 2;
            void DrawPane(int left, string label, BitmapSource image, int x, int y)
            {
                var text = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 16, Brushes.White, 1);
                draw.DrawText(text, new Point(left + 8, 4));
                draw.DrawImage(image, new Rect(left + inset + x * scale, header + y * scale, image.PixelWidth * scale, image.PixelHeight * scale));
            }
            DrawPane(0, "A · 修改前", before, layout.AX, layout.AY);
            DrawPane(pane, "B · 修改后", after, layout.BX, layout.BY);
        }
        var result = new RenderTargetBitmap(2 * pane, height, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return result;
    }
}
