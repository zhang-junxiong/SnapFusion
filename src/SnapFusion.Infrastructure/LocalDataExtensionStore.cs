using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnapFusion.Infrastructure;

/// <summary>A bounded, data-only image presentation preset. It cannot name code or request capabilities.</summary>
public sealed record OutputStylePreset
{
    public required int Padding { get; init; }
    public required string? BackgroundColor { get; init; }
    public required int BorderWidth { get; init; }
    public required string BorderColor { get; init; }
}

public sealed record DataExtensionManifest
{
    public required int SchemaVersion { get; init; }
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string License { get; init; }
    public required string Source { get; init; }
    public string? Description { get; init; }
    public required OutputStylePreset OutputStyle { get; init; }
}

public sealed record InstalledDataExtension(DataExtensionManifest Manifest, bool Enabled);

/// <summary>Only explicitly imported manifests enter this catalog. No directory discovery or executable loading.</summary>
public sealed class LocalDataExtensionStore(string path)
{
    public const int MaximumManifestBytes = 64 * 1024;
    public const int MaximumExtensions = 32;
    private const int MaximumCatalogBytes = 2 * 1024 * 1024;
    private readonly string path = Path.GetFullPath(path);
    private readonly object gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 8,
        WriteIndented = true
    };

    public static DataExtensionManifest ReadManifest(string sourcePath) => ParseManifest(ReadBounded(sourcePath, MaximumManifestBytes));

    public static DataExtensionManifest ParseManifest(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length == 0 || utf8.Length > MaximumManifestBytes)
            throw new InvalidDataException("扩展文件不能为空，且不能超过 64 KiB。");
        if (utf8.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) utf8 = utf8[3..];
        var manifest = Deserialize<DataExtensionManifest>(utf8);
        Validate(manifest);
        return manifest;
    }

    public IReadOnlyList<InstalledDataExtension> Load()
    {
        lock (gate) return ReadCatalog().Extensions.ToArray();
    }

    public void Import(DataExtensionManifest manifest, bool replaceExisting = false)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        Validate(manifest);
        if (JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions).Length > MaximumManifestBytes)
            throw new InvalidDataException("扩展文件不能超过 64 KiB。");
        lock (gate)
        {
            var catalog = ReadCatalog();
            int index = catalog.Extensions.FindIndex(item => item.Manifest.Id == manifest.Id);
            if (index >= 0 && !replaceExisting)
                throw new InvalidOperationException("已存在相同 ID 的扩展；请明确选择替换或取消。");
            if (index < 0 && catalog.Extensions.Count >= MaximumExtensions)
                throw new InvalidDataException("最多保留 32 个本地扩展，请先移除不需要的项目。");
            var imported = new InstalledDataExtension(manifest, Enabled: false);
            if (index < 0) catalog.Extensions.Add(imported); else catalog.Extensions[index] = imported;
            WriteCatalog(catalog);
        }
    }

    public void SetEnabled(string id, bool enabled)
    {
        lock (gate)
        {
            var catalog = ReadCatalog();
            int index = Find(catalog, id);
            catalog.Extensions[index] = catalog.Extensions[index] with { Enabled = enabled };
            WriteCatalog(catalog);
        }
    }

    public void Remove(string id)
    {
        lock (gate)
        {
            var catalog = ReadCatalog();
            catalog.Extensions.RemoveAt(Find(catalog, id));
            WriteCatalog(catalog);
        }
    }

    private static int Find(Catalog catalog, string id)
    {
        int index = catalog.Extensions.FindIndex(item => item.Manifest.Id == id);
        return index >= 0 ? index : throw new InvalidOperationException("所选扩展已被移除，请刷新后重试。");
    }

    private Catalog ReadCatalog()
    {
        if (!File.Exists(path)) return new Catalog { SchemaVersion = 1, Extensions = [] };
        var catalog = Deserialize<Catalog>(ReadBounded(path, MaximumCatalogBytes));
        if (catalog.SchemaVersion != 1 || catalog.Extensions is null || catalog.Extensions.Count > MaximumExtensions)
            throw new InvalidDataException("本地扩展目录版本或数量无效；原文件已保留。");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in catalog.Extensions)
        {
            if (item is null) throw new InvalidDataException("本地扩展目录包含无效项目；原文件已保留。");
            Validate(item.Manifest);
            if (!ids.Add(item.Manifest.Id)) throw new InvalidDataException("本地扩展目录包含重复 ID；原文件已保留。");
        }
        return catalog;
    }

    private void WriteCatalog(Catalog catalog)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(catalog, JsonOptions);
        if (bytes.Length > MaximumCatalogBytes) throw new InvalidDataException("本地扩展目录超过 2 MiB 限制。");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static T Deserialize<T>(ReadOnlySpan<byte> utf8)
    {
        try
        {
            using var document = JsonDocument.Parse(utf8.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
            RejectDuplicateFields(document.RootElement);
            return JsonSerializer.Deserialize<T>(utf8, JsonOptions) ?? throw new InvalidDataException("扩展 JSON 不能为空。");
        }
        catch (JsonException error) { throw new InvalidDataException("扩展 JSON 的版本、字段或格式无效；不支持可执行扩展。", error); }
    }

    private static void RejectDuplicateFields(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in value.EnumerateObject())
            {
                if (!names.Add(field.Name)) throw new InvalidDataException("扩展 JSON 不允许重复字段。");
                RejectDuplicateFields(field.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) RejectDuplicateFields(item);
    }

    private static byte[] ReadBounded(string sourcePath, int limit)
    {
        using var stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length == 0 || stream.Length > limit) throw new InvalidDataException("扩展文件为空或超过大小限制。");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("读取期间扩展文件发生变化，请重试。");
        return bytes;
    }

    private static void Validate(DataExtensionManifest? manifest)
    {
        if (manifest is null || manifest.SchemaVersion != 1) throw new InvalidDataException("只支持 schemaVersion 为 1 的数据型扩展。");
        string? id = manifest.Id;
        if (string.IsNullOrEmpty(id) || id.Length > 64 || !char.IsAsciiLetterLower(id[0]) ||
            id.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c is not '.' and not '-'))
            throw new InvalidDataException("扩展 ID 必须以小写字母开头，且仅含小写字母、数字、点和短横线（最多 64 字符）。");
        Text(manifest.Name, 80, "名称"); Text(manifest.License, 120, "许可证"); Text(manifest.Source, 300, "来源说明");
        if (manifest.Description is not null) Text(manifest.Description, 500, "说明");
        var style = manifest.OutputStyle;
        if (style is null || style.Padding is < 0 or > 512 || style.BorderWidth is < 0 or > 128 ||
            style.BackgroundColor is not null && !Color(style.BackgroundColor) || !Color(style.BorderColor))
            throw new InvalidDataException("留白应为 0–512，边框为 0–128；颜色必须是 #RRGGBB 或 #AARRGGBB，背景也可为 null。");
    }

    private static bool Color(string? value) => value is { Length: 7 or 9 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);
    private static void Text(string? value, int limit, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > limit || value.Any(char.IsControl))
            throw new InvalidDataException($"扩展{label}不能为空、包含控制字符或超过 {limit} 字符。");
    }

    private sealed class Catalog
    {
        public Catalog() { }
        public required int SchemaVersion { get; init; }
        public required List<InstalledDataExtension> Extensions { get; init; }
    }
}
