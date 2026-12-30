using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Core.Capture;

namespace SnapFusion.App.Services;

public static class ImageTransfer
{
    public const long MaximumImagePixels = 32_000_000;

    private static readonly SemaphoreSlim ImportSlot = new(1, 1);

    public static async Task<BitmapSource> LoadFileAsync(string path, long maximumPixels = MaximumImagePixels, CancellationToken cancellationToken = default)
    {
        await ImportSlot.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => LoadFileCore(path, maximumPixels, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally { ImportSlot.Release(); }
    }

    public static BitmapSource LoadFile(string path, long maximumPixels = MaximumImagePixels) => LoadFileCore(path, maximumPixels, default);

    private static BitmapSource LoadFileCore(string path, long maximumPixels, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if(maximumPixels<1||maximumPixels>MaximumImagePixels)throw new ArgumentOutOfRangeException(nameof(maximumPixels));
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Decode(stream,maximumPixels,cancellationToken);
    }

    internal static BitmapSource Decode(Stream stream,long maximumPixels,CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (stream.Length > 128 * 1024 * 1024) throw new InvalidDataException("Image file exceeds the size limit.");
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        if (decoder.Frames.Count == 0) throw new InvalidDataException("Image contains no frame.");
        return CopyPixels(decoder.Frames[0], maximumPixels, cancellationToken);
    }

    public static BitmapSource LoadPng(byte[] png, int? thumbnailWidth = null)
    {
        if (png.Length > 128 * 1024 * 1024) throw new InvalidDataException("Image file exceeds the size limit.");
        using var stream = new MemoryStream(png, writable: false);
        var header = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None).Frames[0];
        if (header.PixelWidth <= 0 || header.PixelHeight <= 0 || (long)header.PixelWidth * header.PixelHeight > MaximumImagePixels)
            throw new InvalidDataException("Image dimensions exceed the pixel limit.");
        int originalWidth = header.PixelWidth, originalHeight = header.PixelHeight;
        stream.Position = 0;
        var image = new BitmapImage(); image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream;
        // Preserve small portraits at native resolution when they already fit the
        // width and pixel budget. Long strips still need an independent height cap.
        if (thumbnailWidth is > 0 && (originalWidth > thumbnailWidth.Value ||
            originalHeight > 2L * thumbnailWidth.Value ||
            (long)originalWidth * originalHeight > (long)thumbnailWidth.Value * thumbnailWidth.Value))
        {
            double factor = (double)thumbnailWidth.Value / Math.Max(originalWidth, originalHeight);
            image.DecodePixelWidth = Math.Max(1, (int)Math.Round(originalWidth * factor));
            image.DecodePixelHeight = Math.Max(1, (int)Math.Round(originalHeight * factor));
        }
        image.EndInit(); image.Freeze();
        return CopyPixels(image);
    }

    public static BitmapSource ReadClipboardImage()
    {
        if (Clipboard.ContainsData("PNG") && Clipboard.GetData("PNG") is MemoryStream png)
        {
            if (png.Length > 128 * 1024 * 1024) throw new InvalidDataException("Clipboard PNG exceeds the size limit.");
            png.Position = 0;
            var decoder = new PngBitmapDecoder(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
            return CopyPixels(decoder.Frames[0]);
        }
        var image = Clipboard.GetImage() ?? throw new InvalidDataException("Clipboard does not contain an image.");
        return CopyPixels(image);
    }

    private static BitmapSource CopyPixels(BitmapSource source, long maximumPixels = MaximumImagePixels, CancellationToken cancellationToken = default)
    {
        if (source.PixelWidth <= 0 || source.PixelHeight <= 0 || (long)source.PixelWidth * source.PixelHeight > maximumPixels)
            throw new InvalidDataException("Image dimensions exceed the pixel limit.");
        cancellationToken.ThrowIfCancellationRequested();
        int stride = checked(source.PixelWidth * 4);
        var pixels = new byte[checked(stride * source.PixelHeight)];
        new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, stride, 0);
        cancellationToken.ThrowIfCancellationRequested();
        var image = BitmapSource.Create(source.PixelWidth, source.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        image.Freeze();
        cancellationToken.ThrowIfCancellationRequested();
        return image;
    }

    public static BitmapSource ToBitmap(CaptureFrame frame)
    {
        var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.Bgra32, frame.Stride);
        bitmap.Freeze();
        return bitmap;
    }

    internal static BitmapSource ToDisplayBitmap(CaptureFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!IsFullyOpaque(frame)) return ToBitmap(frame);
        // Only the display snapshot may advertise an opaque source. The capture buffer
        // and all editing/export conversions retain their original straight BGRA bytes.
        var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null, frame.Bgra32, frame.Stride);
        bitmap.Freeze();
        return bitmap;
    }

    private static bool IsFullyOpaque(CaptureFrame frame)
    {
        int rowBytes = checked(frame.Width * 4);
        var alpha = new Vector<uint>(0xFF000000);
        for (int y = 0; y < frame.Height; y++)
        {
            ReadOnlySpan<byte> row = frame.Bgra32.AsSpan(y * frame.Stride, rowBytes);
            int offset = 0;
            if (BitConverter.IsLittleEndian && System.Numerics.Vector.IsHardwareAccelerated)
            {
                ReadOnlySpan<uint> pixels = MemoryMarshal.Cast<byte, uint>(row);
                int vectorEnd = pixels.Length - pixels.Length % Vector<uint>.Count;
                for (; offset < vectorEnd; offset += Vector<uint>.Count)
                    if (!System.Numerics.Vector.EqualsAll(new Vector<uint>(pixels.Slice(offset, Vector<uint>.Count)) & alpha, alpha)) return false;
            }
            for (; offset < frame.Width; offset++) if (row[offset * 4 + 3] != 255) return false;
        }
        return true;
    }

    public static byte[] EncodePng(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return buffer.ToArray();
    }

    public static Task CopyAsync(BitmapSource image, CancellationToken cancellationToken = default) =>
        CopyAsync(image, Clipboard.SetDataObject, cancellationToken);

    internal static async Task CopyAsync(BitmapSource image, Action<object, bool> setDataObject, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = FrozenCopy(image);
        byte[] encoded = await Task.Run(() => ClipboardPngEncoder.CanUse(snapshot)
            ? ClipboardPngEncoder.Encode(snapshot, cancellationToken) : EncodePng(snapshot), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var data = new DataObject();
        data.SetImage(snapshot);
        using var png = new MemoryStream(encoded, writable: false);
        data.SetData("PNG", png);
        for (int attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { setDataObject(data, true); return; }
            catch (COMException) when (attempt < 5) { await Task.Delay(40 * (attempt + 1), cancellationToken); }
        }
    }

    public static Task SaveAsync(BitmapSource image, string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = FrozenCopy(image);
        return Task.Run(() => Save(snapshot, path, cancellationToken), cancellationToken);
    }

    private static BitmapSource FrozenCopy(BitmapSource image)
    {
        if (image.IsFrozen) return image;
        var snapshot = image.CloneCurrentValue(); snapshot.Freeze(); return snapshot;
    }

    public static void Save(BitmapSource image, string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BitmapEncoder encoder = Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg"
            ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                encoder.Save(stream);
                stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
