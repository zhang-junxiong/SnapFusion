namespace SnapFusion.Ocr;

/// <summary>Straight (not premultiplied) BGRA32 pixels. The caller owns the input until Recognize returns.</summary>
public sealed record OcrRequest(ReadOnlyMemory<byte> Bgra32, int Width, int Height, int Stride,
    string Language = PaddleOcrProvider.DefaultLanguage, bool RetryEmptyLine = false, bool PadLine = false,
    bool LocateCharacters = false);

/// <summary>Axis-aligned bounds in input image pixels; right/bottom are exclusive.</summary>
public readonly record struct OcrBox(int X, int Y, int Width, int Height);

/// <summary>Confidence is null when the engine does not supply a calibrated probability.</summary>
public sealed record OcrLine(string Text, OcrBox Box, double? Confidence)
{
    // Horizontal offsets relative to Box.X at each Unicode text-element boundary.
    public int[]? CharacterEdges { get; init; }
}

public sealed record OcrResult(IReadOnlyList<OcrLine> Lines, string Language)
{
    public string Text => string.Join(Environment.NewLine, Lines.Select(line => line.Text));
}

public sealed record OcrLanguage(string Code, string DisplayName, bool IsAvailable);

public enum OcrErrorCode { InvalidInput, UnsupportedLanguage, ModelUnavailable, RecognitionFailed, RuntimeUnavailable }

/// <summary>Only fixed safe messages are exposed, never model paths or input text.</summary>
public sealed class OcrException(OcrErrorCode code) : Exception(code switch
{
    OcrErrorCode.InvalidInput => "OCR 图像尺寸、像素格式或缓冲区无效或超限。",
    OcrErrorCode.UnsupportedLanguage => "所选 OCR 语言包未安装或不受支持。",
    OcrErrorCode.ModelUnavailable => "本地 OCR 模型缺失、损坏或无法加载。请修复应用安装。",
    OcrErrorCode.RuntimeUnavailable => "所选语言包的本地运行库不可用。请按使用说明检查 Microsoft VC++ x64 运行库，或切回内置中英模型。",
    _ => "OCR 识别未完成。请缩小图像范围后重试。"
})
{
    public OcrErrorCode Code { get; } = code;
}

public interface IOcrProvider : IDisposable
{
    IReadOnlyList<OcrLanguage> SupportedLanguages { get; }

    /// <summary>
    /// CPU-bound: call only from the isolated OCR worker, never from the UI thread.
    /// Cancellation is checked before/after inference; the worker owns hard timeout/termination.
    /// </summary>
    OcrResult Recognize(OcrRequest request, CancellationToken cancellationToken = default);
}
