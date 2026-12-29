using System.Buffers.Binary;
using System.Text.Encodings.Web;
using System.Text.Json;
using SnapFusion.Compare;

namespace SnapFusion.Worker.Protocol;

public enum WorkerOperation { Ocr = 1, DecodeQr = 2, GenerateQr = 3, ScrollBegin = 4, ScrollAppend = 5, ScrollFinish = 6, Compare = 7, ScrollUndo = 8, ScrollSnapshot = 9 }
public sealed record WorkerRequest(WorkerOperation Operation, int Width = 0, int Height = 0,
    string Language = "zh-Hans+en", string? Text = null, int? HeaderRows = null, int? FooterRows = null,
    int SecondWidth = 0, int SecondHeight = 0, ComparisonOptions? Comparison = null,
    bool RetryEmptyLine = false, bool PadLine = false, bool LocateCharacters = false,
    bool Bidirectional = false);
public sealed record TextLine(string Text, int X, int Y, int Width, int Height, double? Confidence = null,
    int[]? CharacterEdges = null);
public sealed record RecognitionBounds(int X, int Y, int Width, int Height);
public sealed record QrCodeItem(string Text, RecognitionBounds? Bounds);
public sealed record WorkerResponse(bool Success, string? ErrorCode = null, IReadOnlyList<TextLine>? Lines = null,
    IReadOnlyList<string>? QrTexts = null, int Width = 0, int Height = 0, ScrollUpdate? Scroll = null, ComparisonMetrics? Comparison = null,
    IReadOnlyList<QrCodeItem>? QrCodes = null);
public sealed record ScrollUpdate(bool Accepted, bool CanContinue, int Width, int Height, int FrameCount,
    int AddedRows, int HeaderRows, int FooterRows, string Code, double? MeanAbsoluteError = null, double? ChangedPixelFraction = null, bool CanUndo = false, int ViewTop = 0);
public sealed record WorkerPacket<T>(T Message, byte[] Pixels);

/// <summary>Length-prefixed JSON metadata followed by bounded raw BGRA pixels; no files or remote endpoints.</summary>
public static class WorkerWire
{
    public const int MaxPixels = 16_777_216;
    public const int MaxPayloadBytes = MaxPixels * 4;
    public const int MaxHeaderBytes = 4 * 1024 * 1024;

    // Pipe JSON is never embedded in HTML. Keep '+' in base64 previews as one byte
    // so a 128 x 72 BGRA thumbnail fits the existing 64 KiB recording header.
    private static readonly JsonSerializerOptions RecordingStatusJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static void ValidateImage(int width, int height, int byteLength)
    {
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384 ||
            (long)width * height > MaxPixels || (long)width * height * 4 != byteLength)
            throw new InvalidDataException("INVALID_IMAGE");
    }

    public static void ValidateComparison(WorkerRequest request,int byteLength)
    {
        if(request.Comparison is null)throw new InvalidDataException("COMPARE_OPTIONS");
        int a=checked(request.Width*request.Height*4),b=checked(request.SecondWidth*request.SecondHeight*4);
        ImageRegistration.ValidateInput(request.Width,request.Height,a);ImageRegistration.ValidateInput(request.SecondWidth,request.SecondHeight,b);
        if((long)a+b!=byteLength||byteLength>MaxPayloadBytes)throw new InvalidDataException("COMPARE_PAYLOAD");
        ImageRegistration.Resolve(request.Width,request.Height,request.SecondWidth,request.SecondHeight,request.Comparison);
    }

    public static async Task WriteAsync<T>(Stream stream, T message, ReadOnlyMemory<byte> pixels, CancellationToken token = default)
    {
        if (pixels.Length > MaxPayloadBytes) throw new InvalidDataException("PAYLOAD_LIMIT");
        byte[] header = JsonSerializer.SerializeToUtf8Bytes(message, message is RecordingStatus ? RecordingStatusJson : null);
        if (header.Length > MaxHeaderBytes) throw new InvalidDataException("HEADER_LIMIT");
        byte[] lengths = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(lengths, header.Length);
        BinaryPrimitives.WriteInt32LittleEndian(lengths.AsSpan(4), pixels.Length);
        await stream.WriteAsync(lengths, token).ConfigureAwait(false);
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        await stream.WriteAsync(pixels, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    public static async Task<WorkerPacket<T>> ReadAsync<T>(Stream stream, CancellationToken token = default, int maxPayloadBytes = MaxPayloadBytes)
    {
        if (maxPayloadBytes < 0 || maxPayloadBytes > MaxPayloadBytes) throw new ArgumentOutOfRangeException(nameof(maxPayloadBytes));
        byte[] lengths = new byte[8];
        await stream.ReadExactlyAsync(lengths, token).ConfigureAwait(false);
        int headerLength = BinaryPrimitives.ReadInt32LittleEndian(lengths);
        int pixelLength = BinaryPrimitives.ReadInt32LittleEndian(lengths.AsSpan(4));
        int headerLimit = typeof(T) == typeof(WorkerRequest) || typeof(T) == typeof(RecordingRequest) || typeof(T) == typeof(RecordingStatus) ? 65536 : MaxHeaderBytes;
        if (headerLength <= 0 || headerLength > headerLimit || pixelLength < 0 || pixelLength > maxPayloadBytes)
            throw new InvalidDataException("PACKET_LIMIT");
        byte[] header = new byte[headerLength];
        await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        T message = JsonSerializer.Deserialize<T>(header, new JsonSerializerOptions { MaxDepth = 16 })
            ?? throw new InvalidDataException("EMPTY_HEADER");
        // Reject inconsistent dimensions before allocating the (larger) image buffer.
        if (message is WorkerRequest request)
        {
            if(request.Operation==WorkerOperation.Compare)ValidateComparison(request,pixelLength);
            else if (request.Operation is WorkerOperation.Ocr or WorkerOperation.DecodeQr or WorkerOperation.ScrollBegin or WorkerOperation.ScrollAppend)
                ValidateImage(request.Width, request.Height, pixelLength);
            else if (request.Operation is not (WorkerOperation.GenerateQr or WorkerOperation.ScrollFinish or WorkerOperation.ScrollUndo or WorkerOperation.ScrollSnapshot) || request.Width != 0 || request.Height != 0 || pixelLength != 0)
                throw new InvalidDataException("INVALID_OPERATION");
        }
        if (message is WorkerResponse response)
        {
            if (pixelLength != 0) ValidateImage(response.Width, response.Height, pixelLength);
            else if (response.Width != 0 || response.Height != 0) throw new InvalidDataException("INVALID_IMAGE");
        }
        if (message is RecordingStatus recording && pixelLength != 0)
            RecordingTrial.Validate(recording, pixelLength);
        byte[] pixels = new byte[pixelLength];
        await stream.ReadExactlyAsync(pixels, token).ConfigureAwait(false);
        return new(message, pixels);
    }
}
