using System.Buffers.Binary;
using System.Text;

namespace SnapFusion.History;

/// <summary>Opt-in local source and annotation payload; never embedded in an exported image.</summary>
public sealed record EditableHistoryData(byte[] OriginalPng, string AnnotationsJson)
{
    public const int MaximumJsonBytes = 8 * 1024 * 1024;
    public const int MaximumEncodedBytes = 128 * 1024 * 1024 + MaximumJsonBytes + 16;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal byte[] Encode()
    {
        ArgumentNullException.ThrowIfNull(OriginalPng);
        ArgumentNullException.ThrowIfNull(AnnotationsJson);
        _ = PngValidation.Validate(OriginalPng);
        int jsonLength = Utf8.GetByteCount(AnnotationsJson);
        if (jsonLength is < 2 or > MaximumJsonBytes) throw new InvalidDataException("Invalid editable annotation length.");
        byte[] bytes = new byte[checked(16 + OriginalPng.Length + jsonLength)];
        "SFEDIT01"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), OriginalPng.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), jsonLength);
        OriginalPng.CopyTo(bytes, 16);
        Utf8.GetBytes(AnnotationsJson, bytes.AsSpan(16 + OriginalPng.Length));
        return bytes;
    }

    internal static EditableHistoryData Decode(byte[] bytes)
    {
        if (bytes.Length < 16 || bytes.Length > MaximumEncodedBytes || !bytes.AsSpan(0, 8).SequenceEqual("SFEDIT01"u8))
            throw new InvalidDataException("Invalid editable history payload.");
        int pngLength = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8));
        int jsonLength = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12));
        if (pngLength is < 45 or > PngValidation.MaximumEncodedBytes || jsonLength is < 2 or > MaximumJsonBytes ||
            16L + pngLength + jsonLength != bytes.Length) throw new InvalidDataException("Invalid editable history lengths.");
        _ = PngValidation.Validate(bytes.AsSpan(16, pngLength));
        return new(bytes.AsSpan(16, pngLength).ToArray(), Utf8.GetString(bytes, 16 + pngLength, jsonLength));
    }
}
