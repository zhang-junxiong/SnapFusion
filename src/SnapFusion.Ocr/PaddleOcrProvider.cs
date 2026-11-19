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
            byte[]? opaque = null;
            try
            {
                // A caller's transparent PNG must not expose hidden RGB as recognized text.
                // Keep our private image copy bounded and erase it even when inference fails.
                opaque = CompositeOnWhite(request, cancellationToken);
                var result = engine.Run(opaque, request.Width, request.Height,
                    sourceStride: checked(request.Width * 4), format: ImagePixelFormat.Bgra32);
                cancellationToken.ThrowIfCancellationRequested();
                return ConvertResult(result, request.Width, request.Height, request.Language);
            }
            catch (OperationCanceledException) { throw; }
            catch (OcrException) { throw; }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // Raw engine messages can contain paths or data; retain only a safe event code.
                throw new OcrException(OcrErrorCode.RecognitionFailed);
            }
            finally
            {
                if (opaque is not null) CryptographicOperations.ZeroMemory(opaque);
            }
        }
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

    private static OcrResult ConvertResult(PaddleOcrResult result, int width, int height, string language)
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
            lines.Add(new OcrLine(line.Text, new OcrBox(x, y, endX - x, endY - y), Confidence: null));
        }
        return new OcrResult(lines.AsReadOnly(), language);
    }
}
