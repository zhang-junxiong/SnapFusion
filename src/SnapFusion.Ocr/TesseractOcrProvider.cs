using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace SnapFusion.Ocr;

/// <summary>Fixed offline language assets and public C API. Instantiate only inside the bounded OCR worker.</summary>
public sealed class TesseractOcrProvider : IOcrProvider
{
    private const int MaxLines = 128, MaxCharacters = 65_536;
    private static readonly object InitializationGate = new();
    private readonly object gate = new();
    private readonly string nativeDirectory, modelDirectory;
    private bool disposed;
    public TesseractOcrProvider() : this(Path.Combine(AppContext.BaseDirectory, "ocr", "tesseract", "x64"),
        Path.Combine(AppContext.BaseDirectory, "ocr", "tesseract", "tessdata")) { }
    internal TesseractOcrProvider(string nativeDirectory, string modelDirectory)
        => (this.nativeDirectory, this.modelDirectory) = (Path.GetFullPath(nativeDirectory), Path.GetFullPath(modelDirectory));
    public IReadOnlyList<OcrLanguage> SupportedLanguages => Array.AsReadOnly(new[]
    {
        new OcrLanguage("en", "English（离线语言包）", File.Exists(Path.Combine(modelDirectory, "eng.traineddata"))),
        new OcrLanguage("de", "Deutsch（离线语言包）", File.Exists(Path.Combine(modelDirectory, "deu.traineddata")))
    });

    public OcrResult Recognize(OcrRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(request);
        (string model, string hash) = request.Language switch
        {
            "en" => ("eng", "7D4322BD2A7749724879683FC3912CB542F19906C83BCC1A52132556427170B2"),
            "de" => ("deu", "19D219BBB6672C869D20A9636C6816A81EB9A71796CB93EBE0CB1530E2CDB22D"),
            _ => throw new OcrException(OcrErrorCode.UnsupportedLanguage)
        };
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            byte[]? rgb = null;
            try
            {
                // Keep a read-only lease through initialization; a model cannot be swapped after verification.
                using var modelFile = Verify(Path.Combine(modelDirectory, model + ".traineddata"), hash, 8 * 1024 * 1024);
                using var native = new NativeApi(nativeDirectory);
                nint engine = native.Create();
                if (engine == 0) throw new OcrException(OcrErrorCode.ModelUnavailable);
                try
                {
                    // This Windows C runtime opens model paths through its ANSI API. Use the
                    // worker's Unicode current directory and an ASCII relative model path.
                    // Restore it before inference; never instantiate this provider in the UI process.
                    lock (InitializationGate)
                    {
                        string previous = Environment.CurrentDirectory;
                        try
                        {
                            Environment.CurrentDirectory = modelDirectory;
                            if (native.Init(engine, ".", model, 1) != 0) throw new OcrException(OcrErrorCode.ModelUnavailable);
                        }
                        finally { Environment.CurrentDirectory = previous; }
                    }
                    native.SetVariable(engine, "debug_file", "NUL");
                    native.PageSegMode(engine, 3); // PSM_AUTO, without a separate OSD model.
                    rgb = CompositeRgb(request, cancellationToken);
                    native.SetImage(engine, rgb, request.Width, request.Height, 3, checked(request.Width * 3));
                    cancellationToken.ThrowIfCancellationRequested();
                    if (native.Recognize(engine, 0) != 0) throw new OcrException(OcrErrorCode.RecognitionFailed);
                    cancellationToken.ThrowIfCancellationRequested();
                    var lines = new List<OcrLine>();
                    int characters = 0;
                    nint iterator = native.GetIterator(engine);
                    if (iterator == 0) return new(lines.AsReadOnly(), request.Language);
                    try
                    {
                        do
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            nint text = native.GetText(iterator, 2); // RIL_TEXTLINE.
                            if (text == 0) continue;
                            string value;
                            try
                            {
                                int bytes = 0;
                                while (bytes <= MaxCharacters * 4 && Marshal.ReadByte(text, bytes) != 0) bytes++;
                                if (bytes > MaxCharacters * 4) throw new OcrException(OcrErrorCode.RecognitionFailed);
                                value = (Marshal.PtrToStringUTF8(text, bytes) ?? "").Trim();
                            }
                            finally { native.DeleteText(text); }
                            if (value.Length == 0) continue;
                            characters = checked(characters + value.Length);
                            if (characters > MaxCharacters || lines.Count >= MaxLines) throw new OcrException(OcrErrorCode.RecognitionFailed);
                            if (native.Bounds(native.PageIterator(iterator), 2, out int left, out int top, out int right, out int bottom) == 0 ||
                                left < 0 || top < 0 || right > request.Width || bottom > request.Height || right <= left || bottom <= top)
                                throw new OcrException(OcrErrorCode.RecognitionFailed);
                            // Tesseract's ranking score is not a calibrated correctness probability.
                            lines.Add(new(value, new(left, top, right - left, bottom - top), Confidence: null));
                        } while (native.Next(iterator, 2) != 0);
                    }
                    finally { native.DeleteIterator(iterator); }
                    return new(lines.AsReadOnly(), request.Language);
                }
                finally { native.DeleteEngine(engine); }
            }
            catch (OperationCanceledException) { throw; }
            catch (OcrException) { throw; }
            catch (Exception error) when (error is not OutOfMemoryException)
            { throw new OcrException(OcrErrorCode.RecognitionFailed); }
            finally { if (rgb is not null) CryptographicOperations.ZeroMemory(rgb); }
        }
    }

    public void Dispose() { lock (gate) disposed = true; }

    private static FileStream Verify(string path, string expected, int maximumBytes)
    {
        FileStream? stream = null;
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is < 1 || stream.Length > maximumBytes || Convert.ToHexString(SHA256.HashData(stream)) != expected)
                throw new InvalidDataException();
            stream.Position = 0;
            return stream;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { stream?.Dispose(); throw new OcrException(OcrErrorCode.ModelUnavailable); }
    }

    private static void Validate(OcrRequest? request)
    {
        if (request is null || request.Width is < 1 or > PaddleOcrProvider.MaxDimension || request.Height is < 1 or > PaddleOcrProvider.MaxDimension ||
            (long)request.Width * request.Height > PaddleOcrProvider.MaxPixelCount || request.Stride < (long)request.Width * 4 ||
            (long)request.Stride * request.Height > PaddleOcrProvider.MaxInputBytes || request.Bgra32.Length > PaddleOcrProvider.MaxInputBytes ||
            (long)(request.Height - 1) * request.Stride + (long)request.Width * 4 > request.Bgra32.Length)
            throw new OcrException(OcrErrorCode.InvalidInput);
    }

    private static byte[] CompositeRgb(OcrRequest request, CancellationToken cancellationToken)
    {
        byte[] rgb = new byte[checked(request.Width * request.Height * 3)];
        try
        {
            var source = request.Bgra32.Span;
            for (int y = 0; y < request.Height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (int x = 0; x < request.Width; x++)
                {
                    int offset = y * request.Stride + x * 4, target = (y * request.Width + x) * 3, alpha = source[offset + 3];
                    for (int c = 0; c < 3; c++) rgb[target + c] = (byte)((source[offset + 2 - c] * alpha + 255 * (255 - alpha) + 127) / 255);
                }
            }
            return rgb;
        }
        catch { CryptographicOperations.ZeroMemory(rgb); throw; }
    }

    private sealed class NativeApi : IDisposable
    {
        private nint leptonica, tesseract;
        internal readonly CreateApi Create;
        internal readonly InitApi Init;
        internal readonly SetVariableApi SetVariable;
        internal readonly IntArgument PageSegMode;
        internal readonly ImageApi SetImage;
        internal readonly RecognizeApi Recognize;
        internal readonly PointerArgument GetIterator, PageIterator;
        internal readonly TextApi GetText;
        internal readonly NextApi Next;
        internal readonly BoundsApi Bounds;
        internal readonly ReleaseApi DeleteEngine, DeleteIterator, DeleteText;
        internal NativeApi(string directory)
        {
            try
            {
                string lept = Path.Combine(directory, "leptonica-1.82.0.dll"), tess = Path.Combine(directory, "tesseract50.dll");
                using var leptFile = Verify(lept, "DFCB3E6ED0B16BC55BFDBCF53543CFE42A354B87C3E35BD3A95EEBF005D73E76", 32 * 1024 * 1024);
                using var tessFile = Verify(tess, "DE4D04EC75095374D98F5DD7A60D14D7E2E0F76589DB693ECCF7AE658BE8CB2B", 32 * 1024 * 1024);
                const DllImportSearchPath search = DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32;
                leptonica = NativeLibrary.Load(lept, typeof(NativeApi).Assembly, search);
                tesseract = NativeLibrary.Load(tess, typeof(NativeApi).Assembly, search);
                Create = Bind<CreateApi>("TessBaseAPICreate"); Init = Bind<InitApi>("TessBaseAPIInit2");
                SetVariable = Bind<SetVariableApi>("TessBaseAPISetVariable"); PageSegMode = Bind<IntArgument>("TessBaseAPISetPageSegMode");
                SetImage = Bind<ImageApi>("TessBaseAPISetImage"); Recognize = Bind<RecognizeApi>("TessBaseAPIRecognize");
                GetIterator = Bind<PointerArgument>("TessBaseAPIGetIterator"); PageIterator = Bind<PointerArgument>("TessResultIteratorGetPageIterator");
                GetText = Bind<TextApi>("TessResultIteratorGetUTF8Text"); Next = Bind<NextApi>("TessResultIteratorNext");
                Bounds = Bind<BoundsApi>("TessPageIteratorBoundingBox"); DeleteEngine = Bind<ReleaseApi>("TessBaseAPIDelete");
                DeleteIterator = Bind<ReleaseApi>("TessResultIteratorDelete"); DeleteText = Bind<ReleaseApi>("TessDeleteText");
            }
            catch (OcrException) { Dispose(); throw; }
            catch (Exception error) when (error is not OutOfMemoryException)
            { Dispose(); throw new OcrException(OcrErrorCode.RuntimeUnavailable); }
        }
        private T Bind<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(tesseract, name));
        public void Dispose()
        {
            if (tesseract != 0) { NativeLibrary.Free(tesseract); tesseract = 0; }
            if (leptonica != 0) { NativeLibrary.Free(leptonica); leptonica = 0; }
        }
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint CreateApi();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int InitApi(nint engine, [MarshalAs(UnmanagedType.LPUTF8Str)] string directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string language, int mode);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetVariableApi(nint engine, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void IntArgument(nint engine, int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ImageApi(nint engine, [In] byte[] pixels, int width, int height, int bytesPerPixel, int bytesPerLine);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int RecognizeApi(nint engine, nint monitor);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint PointerArgument(nint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint TextApi(nint iterator, int level);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NextApi(nint iterator, int level);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int BoundsApi(nint iterator, int level, out int left, out int top, out int right, out int bottom);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ReleaseApi(nint value);
}
