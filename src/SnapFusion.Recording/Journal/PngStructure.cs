using System.Buffers.Binary;

namespace SnapFusion.Recording.Journal;

// Structural integrity only. Actual pixel decoding remains the responsibility of the codec.
internal static class PngStructure
{
    public static void Validate(ReadOnlySpan<byte> png, int width, int height)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (png.Length < 57 || !png[..8].SequenceEqual(signature)) throw new InvalidDataException("PNG_SIGNATURE");
        int position = 8, chunkCount = 0; bool header = false, palette = false, data = false, afterData = false, ended = false;
        int colorType = -1;
        while (position < png.Length)
        {
            if (++chunkCount > 65536 || png.Length - position < 12) throw new InvalidDataException("PNG_CHUNK");
            int length = BinaryPrimitives.ReadInt32BigEndian(png[position..]);
            if (length < 0 || length > png.Length - position - 12) throw new InvalidDataException("PNG_LENGTH");
            var type = png.Slice(position + 4, 4); var bytes = png.Slice(position + 8, length);
            for (int i = 0; i < 4; i++)
                if (!(type[i] is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z')) throw new InvalidDataException("PNG_CHUNK_NAME");
            if ((type[2] & 32) != 0 || Crc(png.Slice(position + 4, length + 4)) != BinaryPrimitives.ReadUInt32BigEndian(png.Slice(position + 8 + length, 4)))
                throw new InvalidDataException("PNG_CRC");
            if (!header && !type.SequenceEqual("IHDR"u8)) throw new InvalidDataException("PNG_ORDER");
            if (type.SequenceEqual("IHDR"u8))
            {
                if (header || position != 8 || length != 13 || BinaryPrimitives.ReadInt32BigEndian(bytes) != width ||
                    BinaryPrimitives.ReadInt32BigEndian(bytes[4..]) != height || bytes[10] != 0 || bytes[11] != 0 || bytes[12] > 1)
                    throw new InvalidDataException("PNG_HEADER");
                colorType = bytes[9]; int depth = bytes[8];
                if (!(colorType switch { 0 => depth is 1 or 2 or 4 or 8 or 16, 2 or 4 or 6 => depth is 8 or 16, 3 => depth is 1 or 2 or 4 or 8, _ => false }))
                    throw new InvalidDataException("PNG_FORMAT");
                header = true;
            }
            else if (type.SequenceEqual("PLTE"u8))
            {
                if (palette || data || length is < 3 or > 768 || length % 3 != 0 || colorType is 0 or 4) throw new InvalidDataException("PNG_PALETTE");
                palette = true;
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                if (afterData || (colorType == 3 && !palette)) throw new InvalidDataException("PNG_ORDER");
                data = true;
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                if (!data || length != 0 || position + 12 != png.Length) throw new InvalidDataException("PNG_END");
                ended = true;
            }
            else if ((type[0] & 32) == 0) throw new InvalidDataException("PNG_CRITICAL_CHUNK");
            if (data && !type.SequenceEqual("IDAT"u8)) afterData = true;
            position += length + 12;
        }
        if (!ended) throw new InvalidDataException("PNG_INCOMPLETE");
    }

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        uint value = uint.MaxValue;
        foreach (byte item in bytes) value = Table[(value ^ item) & 255] ^ (value >> 8);
        return ~value;
    }
    private static readonly uint[] Table = BuildTable();
    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            uint value = index;
            for (int bit = 0; bit < 8; bit++) value = (value >> 1) ^ ((value & 1) == 0 ? 0 : 0xEDB88320u);
            table[index] = value;
        }
        return table;
    }
}
