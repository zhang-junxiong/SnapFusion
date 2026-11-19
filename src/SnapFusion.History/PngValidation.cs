using System.Buffers.Binary;

namespace SnapFusion.History;

internal static class PngValidation
{
    internal const int MaximumEncodedBytes = 128 * 1024 * 1024;
    private static readonly uint[] CrcTable = CreateCrcTable();
    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];

    // History receives an already composed image. Check the complete PNG container and CRCs
    // without loading a second decoded image into the capture process.
    internal static (int Width, int Height) Validate(ReadOnlySpan<byte> data)
    {
        if (data.Length < 45 || data.Length > MaximumEncodedBytes || !data[..8].SequenceEqual(Signature))
            throw new InvalidDataException("Invalid or oversized PNG image.");
        int position = 8, width = 0, height = 0;
        bool header = false, imageData = false, ended = false;
        while (position < data.Length)
        {
            if (data.Length - position < 12) throw new InvalidDataException("Truncated PNG chunk.");
            uint length = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(position, 4));
            if (length > int.MaxValue || (long)position + length + 12 > data.Length)
                throw new InvalidDataException("Invalid PNG chunk length.");
            int count = (int)length;
            ReadOnlySpan<byte> type = data.Slice(position + 4, 4);
            ReadOnlySpan<byte> payload = data.Slice(position + 8, count);
            uint expectedCrc = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(position + 8 + count, 4));
            if (Crc32(data.Slice(position + 4, count + 4)) != expectedCrc)
                throw new InvalidDataException("PNG checksum mismatch.");
            if (!header && !type.SequenceEqual("IHDR"u8)) throw new InvalidDataException("Missing PNG header.");
            if (type.SequenceEqual("IHDR"u8))
            {
                if (header || count != 13) throw new InvalidDataException("Invalid PNG header.");
                uint unsignedWidth = BinaryPrimitives.ReadUInt32BigEndian(payload[..4]);
                uint unsignedHeight = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(4, 4));
                if (unsignedWidth == 0 || unsignedHeight == 0 || unsignedWidth > 32768 ||
                    unsignedHeight > 32768 || (long)unsignedWidth * unsignedHeight > 64_000_000)
                    throw new InvalidDataException("PNG dimensions exceed the history limit.");
                byte depth = payload[8], color = payload[9];
                bool validDepth = color switch
                {
                    0 => depth is 1 or 2 or 4 or 8 or 16,
                    2 or 4 or 6 => depth is 8 or 16,
                    3 => depth is 1 or 2 or 4 or 8,
                    _ => false
                };
                if (!validDepth || payload[10] != 0 || payload[11] != 0 || payload[12] > 1)
                    throw new InvalidDataException("Unsupported PNG header.");
                width = (int)unsignedWidth;
                height = (int)unsignedHeight;
                header = true;
            }
            else if (type.SequenceEqual("IDAT"u8)) imageData = true;
            else if (type.SequenceEqual("IEND"u8))
            {
                if (count != 0 || !imageData || position + 12 != data.Length)
                    throw new InvalidDataException("Invalid PNG ending.");
                ended = true;
            }
            position += count + 12;
        }
        if (!ended) throw new InvalidDataException("Incomplete PNG image.");
        return (width, height);
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = uint.MaxValue;
        foreach (byte item in bytes)
            crc = (crc >> 8) ^ CrcTable[(crc ^ item) & 255];
        return ~crc;
    }

    private static uint[] CreateCrcTable()
    {
        uint[] table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            uint value = index;
            for (int bit = 0; bit < 8; bit++) value = (value >> 1) ^ (0xedb88320u & (uint)-(int)(value & 1));
            table[index] = value;
        }
        return table;
    }
}
