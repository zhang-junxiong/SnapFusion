using System.Security.Cryptography;
using Sdcb.SimdPaddleOCR;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Tiny;
using Sdcb.SimdPaddleOCR.Models.TextLineOrientation;

namespace SnapFusion.Ocr;

/// <summary>Offline embedded PP-OCRv6 tiny model. No network client, image files or persistent OCR text.</summary>
public sealed class PaddleOcrProvider : IOcrProvider
{
    public const string DefaultLanguage = "zh-Hans+en";
    public const int MaxPixelCount = 16_777_216;
    public const int MaxDimension = 16_384;
    public const int MaxInputBytes = 128 * 1024 * 1024;
    private const int MaxLines = 128;
    private const int MaxTextCharacters = 65_536;
    private static readonly IReadOnlyList<OcrLanguage> Languages = Array.AsReadOnly(
        new[] { new OcrLanguage(DefaultLanguage, "中文与英文（内置混合模型）", true) });
    private readonly object gate = new();
    private readonly Func<string, Stream> openModel;
    private PaddleOcrAll? engine;
    private bool disposed;

    public PaddleOcrProvider() : this(OpenEmbeddedModel) { }

    // Tests can supply missing/corrupt streams without changing deployed resources or user files.
    internal PaddleOcrProvider(Func<string, Stream> openModel) => this.openModel = openModel;

    public IReadOnlyList<OcrLanguage> SupportedLanguages => Languages;

    public OcrResult Recognize(OcrRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(request);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            engine ??= LoadEngine();
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return RecognizeRegions(request, RunRegion, cancellationToken);
            }
            catch (OperationCanceledException) { throw; }
            catch (OcrException) { throw; }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // Raw engine messages can contain paths or data; retain only a safe event code.
                throw new OcrException(OcrErrorCode.RecognitionFailed);
            }
        }
    }

    private OcrResult RunRegion(OcrRequest region, CancellationToken token)
    {
        // Each slice is flattened independently. Never expose transparent RGB to the model.
        byte[] opaque = CompositeOnWhite(region, token);
        try
        {
            OcrResult Read(byte[] pixels, int height)
            {
                token.ThrowIfCancellationRequested();
                var result = engine!.Run(pixels, region.Width, height, returnCtcAlignment: region.LocateCharacters,
                    sourceStride: checked(region.Width * 4), format: ImagePixelFormat.Bgra32);
                token.ThrowIfCancellationRequested();
                return ConvertResult(result, region.Width, height, region.Language, region.LocateCharacters);
            }
            return ReadLineWithFallback(region, opaque, Read, token);
        }
        finally { CryptographicOperations.ZeroMemory(opaque); }
    }

    internal static OcrResult ReadLineWithFallback(OcrRequest input, byte[] opaque,
        Func<byte[], int, OcrResult> read, CancellationToken token)
    {
        // Operate only on flattened, visible pixels. The two margins never sample beyond the crop.
        if (!(input.RetryEmptyLine || input.PadLine) || input.Height > 48 || input.Width < 6 * input.Height)
            return read(opaque, input.Height);
        if (!input.PadLine)
        {
            var first = read(opaque, input.Height);
            if (first.Lines.Count != 0) return first;
        }
        token.ThrowIfCancellationRequested();
        const int margin = 48;
        int stride = checked(input.Width * 4);
        byte[] extended = new byte[stride * (input.Height + 2 * margin)];
        try
        {
            var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(extended.AsSpan());
            pixels.Fill(BitConverter.ToUInt32(opaque, 0));
            opaque.CopyTo(extended, margin * stride);
            var retry = read(extended, input.Height + 2 * margin);
            var lines = new List<OcrLine>();
            foreach (var line in retry.Lines)
            {
                int y = Math.Max(0, line.Box.Y - margin);
                int bottom = Math.Min(input.Height, line.Box.Y + line.Box.Height - margin);
                if (bottom > y) lines.Add(line with { Box = line.Box with { Y = y, Height = bottom - y } });
            }
            return new OcrResult(lines, retry.Language);
        }
        finally { CryptographicOperations.ZeroMemory(extended); }
    }

    // Keep the detector's 960px long-side rescale from reducing glyphs to a few pixels.
    // All slices remain in the same cancellable worker with one model instance.
    internal static OcrResult RecognizeRegions(OcrRequest request,
        Func<OcrRequest, CancellationToken, OcrResult> recognize, CancellationToken token)
    {
        const int extent = 1920, overlap = 48;
        int length = Math.Max(request.Width, request.Height);
        if (length <= extent || length < 2 * Math.Min(request.Width, request.Height))
            return recognize(request, token);
        bool vertical = request.Height >= request.Width;
        var merged = new List<OcrLine>();
        int chars = 0;
        for (int start = 0; start < length; start += extent - overlap)
        {
            token.ThrowIfCancellationRequested();
            int size = Math.Min(length - start, extent);
            int x = vertical ? 0 : start, y = vertical ? start : 0;
            int width = vertical ? request.Width : size, height = vertical ? size : request.Height;
            int offset = checked(y * request.Stride + x * 4);
            var input = new OcrRequest(request.Bgra32.Slice(offset, checked((height - 1) * request.Stride + width * 4)),
                width, height, request.Stride, request.Language, LocateCharacters: request.LocateCharacters);
            int prior = merged.Count;
            foreach (var local in recognize(input, token).Lines)
            {
                var box = local.Box with { X = local.Box.X + x, Y = local.Box.Y + y };
                var line = local with { Box = box };
                int index = -1;
                if (start != 0 && (vertical ? local.Box.Y : local.Box.X) < overlap)
                    index = merged.FindIndex(0, prior, old => SameLine(old, line));
                if (index >= 0)
                {
                    var previous = merged[index];
                    if (line.Text.Length <= previous.Text.Length) continue;
                    chars -= previous.Text.Length;
                    merged[index] = line;
                }
                else merged.Add(line);
                chars = checked(chars + line.Text.Length);
                if (chars > MaxTextCharacters) throw new OcrException(OcrErrorCode.RecognitionFailed);
            }
            if (start + size == length) break;
        }
        token.ThrowIfCancellationRequested();
        return new OcrResult(merged.OrderBy(line => line.Box.Y).ThenBy(line => line.Box.X).ToArray(), request.Language);
    }

    private static bool SameLine(OcrLine a, OcrLine b)
    {
        var p = a.Box; var q = b.Box;
        int w = Math.Min(p.X + p.Width, q.X + q.Width) - Math.Max(p.X, q.X);
        int h = Math.Min(p.Y + p.Height, q.Y + q.Height) - Math.Max(p.Y, q.Y);
        if (w * 2 < Math.Min(p.Width, q.Width) || h * 2 < Math.Min(p.Height, q.Height)) return false;
        string first = a.Text.Replace(" ", ""), second = b.Text.Replace(" ", "");
        return first.Contains(second, StringComparison.OrdinalIgnoreCase) || second.Contains(first, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            engine?.Dispose();
            engine = null;
        }
    }

    private static void Validate(OcrRequest? request)
    {
        if (request is null || request.Width is < 1 or > MaxDimension || request.Height is < 1 or > MaxDimension ||
            (long)request.Width * request.Height > MaxPixelCount || request.Stride < (long)request.Width * 4 ||
            (long)request.Stride * request.Height > MaxInputBytes || request.Bgra32.Length > MaxInputBytes ||
            (long)(request.Height - 1) * request.Stride + (long)request.Width * 4 > request.Bgra32.Length)
            throw new OcrException(OcrErrorCode.InvalidInput);
        if (!string.Equals(request.Language, DefaultLanguage, StringComparison.Ordinal))
            throw new OcrException(OcrErrorCode.UnsupportedLanguage);
    }

    private PaddleOcrAll LoadEngine()
    {
        try
        {
            using var detection = OpenVerified("detection", "193BAB7A04FCA699A6C82E6ABB5B81BDB28177F0ABD4062552B04908DAFB19F8");
            using var orientation = OpenVerified("orientation", "DD8B2B61983D76AB230A58DA9E0E0E84956B71C3877F2CE6E438FE22D74D2CF2");
            using var recognition = OpenVerified("recognition", "9EF676D6ED3C88256A2D92C640C44F25B0C40947E111B14B8BE8F594091563E6");
            using var dictionary = OpenVerified("dictionary", "5911341B8D8BDEF3924E1AB7C85094F09CF05107D9983476A10C0EE57DAC1D82");
            return PaddleOcrAll.Load(detection, orientation, recognition, dictionary, new PaddleOcrOptions
            {
                LineWorkerCount = 2, DetIntraOpThreads = 2, MaxCropPixels = 1_048_576,
                Detector = new() { Backend = OcrBackend.Cpu, MaxPooledSessions = 1, MaxImagePixels = MaxPixelCount, LimitSideLength = 960, MaxCandidates = MaxLines },
                Recognizer = new() { Backend = OcrBackend.Cpu, MaxPooledSessions = 2, MaxImagePixels = MaxPixelCount },
                Classifier = new() { Backend = OcrBackend.Cpu, MaxPooledSessions = 2, MaxImagePixels = MaxPixelCount }
            });
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            throw new OcrException(OcrErrorCode.ModelUnavailable);
        }
    }

    private Stream OpenVerified(string asset, string expectedSha256)
    {
        var stream = openModel(asset);
        try
        {
            if (!stream.CanSeek || stream.Length is < 1 or > 8 * 1024 * 1024 ||
                !string.Equals(Convert.ToHexString(SHA256.HashData(stream)), expectedSha256, StringComparison.Ordinal))
                throw new InvalidDataException();
            stream.Position = 0;
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static Stream OpenEmbeddedModel(string asset) => asset switch
    {
        "detection" => ChineseV6TinyModel.Detection.OpenRead(),
        "recognition" => ChineseV6TinyModel.Recognition.OpenRead(),
        "dictionary" => ChineseV6TinyModel.Dictionary.OpenRead(),
        "orientation" => TextLineOrientationModel.Provider.OpenRead(),
        _ => throw new InvalidDataException()
    };

    private static byte[] CompositeOnWhite(OcrRequest request, CancellationToken cancellationToken)
    {
        byte[] output = new byte[checked(request.Width * request.Height * 4)];
        try
        {
            var input = request.Bgra32.Span;
            for (int y = 0; y < request.Height; y++)
            {
                if ((y & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
                int sourceRow = y * request.Stride, outputRow = y * request.Width * 4;
                for (int x = 0; x < request.Width; x++)
                {
                    int source = sourceRow + x * 4, target = outputRow + x * 4;
                    int alpha = input[source + 3];
                    for (int channel = 0; channel < 3; channel++)
                        output[target + channel] = (byte)((input[source + channel] * alpha + 255 * (255 - alpha) + 127) / 255);
                    output[target + 3] = 255;
                }
            }
            return output;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(output);
            throw;
        }
    }

    // Estimated CTC positions are useful only if they describe the full horizontal line.
    // Keep the text even when a vertical or uncertain run has no safe per-character mapping.
    private static int[]? CharacterEdges(PaddleOcrLine line, OcrBox box)
    {
        if (box.Height > 2 * box.Width || line.Text.Length > 4096) return null;
        var chars = line.EstimateCharacterBoxes();
        if (chars.Length < 2 || chars.Length > box.Width) return null;
        var starts = System.Globalization.StringInfo.ParseCombiningCharacters(line.Text);
        if (starts.Length != chars.Length) return null;
        var edges = new int[chars.Length + 1];
        double previous = 0;
        for (int i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            int end = i + 1 == chars.Length ? line.Text.Length : starts[i + 1];
            if (!line.Text.AsSpan(starts[i], end - starts[i]).SequenceEqual(c.Text)) return null;
            double center = (c.X1 + c.X2 + c.X3 + c.X4) / 4d - box.X;
            if (!double.IsFinite(center) || i > 0 && center <= previous) return null;
            if (i > 0)
                edges[i] = Math.Clamp((int)Math.Round((previous + center) / 2), edges[i-1] + 1, box.Width - (chars.Length - i));
            previous = center;
        }
        edges[^1] = box.Width;
        return edges;
    }

    private static OcrResult ConvertResult(PaddleOcrResult result, int width, int height, string language, bool locateCharacters)
    {
        if (result.Lines.Length > MaxLines) throw new OcrException(OcrErrorCode.RecognitionFailed);
        var lines = new List<OcrLine>(result.Lines.Length);
        int characters = 0;
        foreach (var line in result.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text)) continue;
            characters = checked(characters + line.Text.Length);
            if (characters > MaxTextCharacters) throw new OcrException(OcrErrorCode.RecognitionFailed);
            float left = float.PositiveInfinity, top = float.PositiveInfinity;
            float right = float.NegativeInfinity, bottom = float.NegativeInfinity;
            for (int index = 0; index < 4; index++)
            {
                var point = line.Box[index];
                if (!float.IsFinite(point.X) || !float.IsFinite(point.Y))
                    throw new OcrException(OcrErrorCode.RecognitionFailed);
                left = Math.Min(left, point.X); top = Math.Min(top, point.Y);
                right = Math.Max(right, point.X); bottom = Math.Max(bottom, point.Y);
            }
            int x = (int)Math.Floor(Math.Clamp(left, 0, width)), y = (int)Math.Floor(Math.Clamp(top, 0, height));
            int endX = (int)Math.Ceiling(Math.Clamp(right, 0, width)), endY = (int)Math.Ceiling(Math.Clamp(bottom, 0, height));
            if (endX <= x || endY <= y) throw new OcrException(OcrErrorCode.RecognitionFailed);
            // Upstream 2.0.0 fused CTC exposes average raw projection logits; never present them as a probability.
            var box = new OcrBox(x, y, endX - x, endY - y);
            lines.Add(new OcrLine(line.Text, box, Confidence: null)
            {
                CharacterEdges = locateCharacters ? CharacterEdges(line, box) : null
            });
        }
        return new OcrResult(lines.AsReadOnly(), language);
    }
}
