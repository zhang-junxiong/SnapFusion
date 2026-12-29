using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace SnapFusion.Infrastructure;

/// <summary>SF1 stores literal ranges of the release ZIP interleaved with reproducible deflate streams.
/// It never patches an installed file. The resulting ZIP must match the full GitHub asset byte for byte.</summary>
public static class DeltaArchive
{
    public sealed record Segment(string Name, long Offset, long Bytes, long SourceBytes, string SourceHash);
    public sealed record Manifest(string From, string To, string ZipHash, long ZipLength, Segment[] Segments);
    private const int MaxHeader = 4 * 1024 * 1024;
    private const int Block = 131072;

    public static string Name(string from, string to) => $"SnapFusion-{to}-win-x64.from-{from}.sfd";

    public static void WriteHeader(Stream output, Manifest manifest)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
        if (bytes.Length > MaxHeader) throw Invalid();
        Span<byte> header = stackalloc byte[8];
        "SFD1"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], bytes.Length);
        output.Write(header);
        output.Write(bytes);
    }

    private static Manifest ReadHeader(Stream input)
    {
        Span<byte> header = stackalloc byte[8];
        input.ReadExactly(header);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        if (!header[..4].SequenceEqual("SFD1"u8) || length is <= 0 or > MaxHeader || length > input.Length - 8)
            throw Invalid();
        var bytes = new byte[length];
        input.ReadExactly(bytes);
        try { return JsonSerializer.Deserialize<Manifest>(bytes, new JsonSerializerOptions { MaxDepth = 8 }) ?? throw Invalid(); }
        catch (JsonException) { throw Invalid(); }
    }

    private static InvalidDataException Invalid() => new("增量数据无法验证。");

    // Fixed input block boundaries make compression reproducible for ZIPs produced by Publish.ps1.
    public static string Deflate(Stream input, Stream output, long length, byte[] buffer, CancellationToken token)
    {
        if (length < 0 || buffer.Length < Block) throw Invalid();
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var compressed = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true);
        while (length > 0)
        {
            token.ThrowIfCancellationRequested();
            int count = (int)Math.Min(Block, length);
            input.ReadExactly(buffer, 0, count);
            sha.AppendData(buffer, 0, count);
            compressed.Write(buffer, 0, count);
            length -= count;
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    public static void Rebuild(string deltaPath, string sourceDirectory, string outputPath, UpdatePackage target,
        string from, CancellationToken token, Action<long>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        using var patch = File.OpenRead(deltaPath);
        var manifest = ReadHeader(patch);
        if (manifest.From != from || manifest.To != target.Version || manifest.ZipLength != target.Size ||
            target.Size is <= 0 or > GitHubUpdateClient.MaximumPackageBytes ||
            !string.Equals(manifest.ZipHash, target.Sha256, StringComparison.OrdinalIgnoreCase) ||
            manifest.Segments is not { Length: > 0 and <= 20000 } || patch.Length >= target.Size)
            throw Invalid();
        string root = Path.GetFullPath(sourceDirectory);
        InPlaceUpdate.EnsureRegularPath(root);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long cursor = 0, remaining = 2L * 1024 * 1024 * 1024;
        long literals = target.Size;
        foreach (var s in manifest.Segments)
        {
            if (s is null || s.Name is not { Length: > 0 and <= 1024 } || s.Name.Contains('\\') ||
                s.Name.StartsWith(".snapfusion-update", StringComparison.OrdinalIgnoreCase) ||
                s.Name.Split('/').Any(InPlaceUpdate.InvalidPart) || !seen.Add(s.Name) ||
                s.Offset < cursor || s.Offset > target.Size || s.Bytes <= 0 || s.Bytes > target.Size - s.Offset ||
                s.SourceBytes <= 0 || s.SourceBytes > remaining || s.SourceHash is not { Length: 64 }) throw Invalid();
            cursor = s.Offset + s.Bytes;
            remaining -= s.SourceBytes;
            literals -= s.Bytes;
        }
        if (patch.Length - patch.Position != literals) throw Invalid();
        bool created = false;
        try
        {
            using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, Block);
            created = true;
            var buffer = new byte[Block];
            void CopyLiteral(long end)
            {
                while (output.Position < end)
                {
                    token.ThrowIfCancellationRequested();
                    int size = (int)Math.Min(end - output.Position, buffer.Length);
                    patch.ReadExactly(buffer, 0, size);
                    output.Write(buffer, 0, size);
                }
            }
            foreach (var s in manifest.Segments)
            {
                token.ThrowIfCancellationRequested();
                CopyLiteral(s.Offset);
                string source = Path.Combine(root, s.Name);
                InPlaceUpdate.EnsureRegularPath(source);
                using var file = File.OpenRead(source);
                if (file.Length != s.SourceBytes ||
                    !Deflate(file, output, s.SourceBytes, buffer, token).Equals(s.SourceHash, StringComparison.OrdinalIgnoreCase) ||
                    output.Position != s.Offset + s.Bytes) throw Invalid();
                progress?.Invoke(output.Position);
            }
            CopyLiteral(target.Size);
            if (patch.Position != patch.Length || output.Length != target.Size) throw Invalid();
            output.Position = 0;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int count;
            while ((count = output.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                sha.AppendData(buffer, 0, count);
            }
            if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(target.Sha256, StringComparison.OrdinalIgnoreCase))
                throw Invalid();
            token.ThrowIfCancellationRequested();
        }
        catch
        {
            if (created) File.Delete(outputPath);
            throw;
        }
    }
}
