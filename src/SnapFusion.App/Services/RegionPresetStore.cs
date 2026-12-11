using System.IO;
using System.Text.Json;

namespace SnapFusion.App.Services;

/// <summary>User-named capture coordinates; the file contains no images or application titles.</summary>
internal sealed class RegionPresetStore(string path)
{
    internal sealed record Item(string Name, string Layout, int X, int Y, int Width, int Height)
    {
        public LastCaptureRegion ToRegion()
        {
            if (Layout is not { Length: 64 } || !Layout.All(Uri.IsHexDigit) ||
                Width <= 0 || Height <= 0 || (long)X + Width > int.MaxValue || (long)Y + Height > int.MaxValue)
                throw new InvalidDataException("选区文件中的显示布局或坐标无效。");
            return new(Layout, new(X, Y, Width, Height));
        }
    }

    private sealed record Manifest(int Version, Item[] Regions);
    private const int Limit = 24;
    private const int MaxBytes = 64 * 1024;
    private readonly string filePath = Path.GetFullPath(path);

    public IReadOnlyList<Item> Load()
    {
        if (!File.Exists(filePath)) return [];
        using var stream = File.OpenRead(filePath);
        if (stream.Length is <= 0 or > MaxBytes) throw new InvalidDataException("选区文件大小异常。");
        var data = JsonSerializer.Deserialize<Manifest>(stream);
        if (data is not { Version: 1, Regions: not null } || data.Regions.Length > Limit)
            throw new InvalidDataException("暂不支持该选区文件。");
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in data.Regions)
        {
            if (item is null || !ValidName(item.Name) || !unique.Add(item.Name))
                throw new InvalidDataException("选区文件中的名称无效或重复。");
            _ = item.ToRegion();
        }
        return data.Regions;
    }

    public void Save(string name, LastCaptureRegion region, bool allowReplace = false)
    {
        name = name.Trim();
        if (!ValidName(name)) throw new ArgumentException("请填写 1 至 48 个字符的选区名称。");
        var a = region.Area;
        var item = new Item(name, region.DisplayKey, a.X, a.Y, a.Width, a.Height);
        _ = item.ToRegion();
        var entries = Load().ToList();
        int index = entries.FindIndex(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            if (!allowReplace) throw new InvalidOperationException("这个名称已存在，请使用其他名称或确认替换。");
            entries[index] = item;
        }
        else
        {
            if (entries.Count >= Limit) throw new InvalidOperationException($"最多可保存 {Limit} 个常用选区，请先移除一个。");
            entries.Add(item);
        }
        Write(entries);
    }

    public void Remove(string name)
    {
        var entries = Load().ToList();
        if (entries.RemoveAll(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)) != 0)
            Write(entries);
    }

    private static bool ValidName(string? name) =>
        name is { Length: > 0 and <= 48 } && name == name.Trim() && !name.Any(char.IsControl);

    private void Write(List<Item> entries)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(new Manifest(1, entries.ToArray()));
        if (data.Length > MaxBytes) throw new InvalidDataException("保存的选区过多。");
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        string temporary = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(true);
            }
            File.Move(temporary, filePath, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
