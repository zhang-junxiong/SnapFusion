using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using SnapFusion.Infrastructure;

if (args.Length != 4) throw new ArgumentException("Expected base version, installed directory, target version and target ZIP.");
string from = args[0], root = Path.GetFullPath(args[1]), to = args[2], path = Path.GetFullPath(args[3]);
if (UpdateVersion.Parse(from) is not { } prior || prior.ToString() != from ||
    UpdateVersion.Parse(to) is not { } next || next.ToString() != to || next.CompareTo(prior) <= 0 ||
    Path.GetFileName(path) != $"SnapFusion-{to}-win-x64.zip")
    throw new ArgumentException("Check the canonical version numbers and target filename.");
string destination = Path.Combine(Path.GetDirectoryName(path)!, DeltaArchive.Name(from,to));
if (File.Exists(destination)) throw new IOException("Delta already exists.");
using var zip = ZipFile.OpenRead(path);
using var raw = File.OpenRead(path);
var target = new UpdatePackage(to, Path.GetFileName(path), new Uri(path),
    Convert.ToHexString(SHA256.HashData(raw)), raw.Length, "", true);
var entries = new List<DeltaArchive.Segment>();
byte[] header = new byte[30], buffer = new byte[131072], compare = new byte[buffer.Length];
long position = 0;
foreach (var e in zip.Entries)
{
    raw.Position = position;
    raw.ReadExactly(header);
    if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x04034b50 ||
        (BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6)) & 9) != 0 ||
        BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(18)) != e.CompressedLength)
        throw new InvalidDataException("Unsupported ZIP headers. Use a ZIP created by Publish.ps1.");
    int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26));
    var name = new byte[nameLength];
    raw.ReadExactly(name);
    if (Encoding.UTF8.GetString(name) != e.FullName) throw new InvalidDataException("Inconsistent local ZIP entry.");
    raw.Position += BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28));
    long start = raw.Position;
    position = start + e.CompressedLength;
    if (e.Length == 0 || e.CompressedLength < 256 || BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8)) != 8) continue;
    var relative = e.FullName.Replace('\\','/');
    if (relative.Split('/').Any(p => p is "" or "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
        throw new InvalidDataException("Unsafe ZIP entry.");
    string local = Path.Combine(root,relative);
    if (!File.Exists(local) || new FileInfo(local).Length != e.Length) continue;
    for (string? part = local; part is not null; part = Path.GetDirectoryName(part))
        if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("Unexpected link in input.");
    using var file = File.OpenRead(local);
    using var candidate = new MemoryStream();
    string hash = DeltaArchive.Deflate(file,candidate,file.Length,buffer,CancellationToken.None);
    if (candidate.Length != e.CompressedLength) continue;
    int read = 0;
    while (read < candidate.Length)
    {
        int count = (int)Math.Min(candidate.Length - read,compare.Length);
        raw.ReadExactly(compare,0,count);
        if (!compare.AsSpan(0,count).SequenceEqual(candidate.GetBuffer().AsSpan(read,count))) break;
        read += count;
    }
    if (read == candidate.Length) entries.Add(new(relative,start,candidate.Length,file.Length,hash));
}

string temp = destination + "." + Guid.NewGuid().ToString("N") + ".partial", verify = temp + ".zip";
try
{
    if (entries.Count == 0) throw new InvalidDataException("No reproducible byte ranges.");
    using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
    {
        DeltaArchive.WriteHeader(output, new(from,to,target.Sha256,target.Size,entries.ToArray()));
        raw.Position = 0;
        void CopyTo(long end)
        {
            while (raw.Position < end)
            {
                int bytes = (int)Math.Min(end - raw.Position,buffer.Length);
                raw.ReadExactly(buffer,0,bytes);
                output.Write(buffer,0,bytes);
            }
        }
        foreach (var entry in entries)
        {
            CopyTo(entry.Offset);
            raw.Position += entry.Bytes;
        }
        CopyTo(raw.Length);
    }
    DeltaArchive.Rebuild(temp,root,verify,target,from,CancellationToken.None);
    File.Move(temp,destination);
    Console.WriteLine($"Verified {entries.Count} reused streams. {new FileInfo(destination).Length:N0} / {target.Size:N0} bytes. ZIP SHA256 {target.Sha256}");
}
finally
{
    File.Delete(temp); File.Delete(verify);
}
