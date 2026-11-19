using System.IO;
using System.Text.Json;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App.Services;

/// <summary>Explicitly saved layout metadata only; never stores or loads image content.</summary>
internal sealed class PinLayoutStore(string path)
{
    private const int MaximumBytes = 128 * 1024;
    private readonly string filePath = Path.GetFullPath(path);
    private readonly object gate = new();
    private sealed record Manifest(int SchemaVersion, PinLayoutPreset[] Presets);
    private static readonly JsonSerializerOptions Options = new() { MaxDepth = 12, WriteIndented = true };

    public IReadOnlyList<PinLayoutPreset> Load()
    {
        lock (gate)
        {
            CheckPath();
            if (!File.Exists(filePath)) return Array.Empty<PinLayoutPreset>();
            using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length is <= 0 or > MaximumBytes) throw new InvalidDataException("布局预设文件大小无效；原文件未更改。");
            var manifest = JsonSerializer.Deserialize<Manifest>(file, Options);
            if (manifest?.SchemaVersion != 1 || manifest.Presets is null || manifest.Presets.Length > 20)
                throw new InvalidDataException("布局预设文件损坏或版本较新；原文件未更改。");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var preset in manifest.Presets)
            {
                if (preset is null) throw new InvalidDataException("布局预设含空项目。");
                preset.Validate();
                if (!names.Add(preset.Name)) throw new InvalidDataException("布局预设名称重复。");
            }
            return Array.AsReadOnly(manifest.Presets);
        }
    }

    public void Save(PinLayoutPreset preset, bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(preset); preset.Validate();
        // Snapshot caller-owned collections before validation/write; no shared mutable list is retained.
        preset = preset with { Slots = Array.AsReadOnly(preset.Slots.ToArray()) };
        preset.Validate();
        lock (gate)
        {
            var presets = Load().ToList();
            int index = presets.FindIndex(item => item.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                if (!overwrite) throw new InvalidOperationException("同名布局已存在，请确认覆盖或使用其他名称。");
                presets[index] = preset;
            }
            else
            {
                if (presets.Count >= 20) throw new InvalidOperationException("最多保存20个布局，请先删除不再使用的布局。");
                presets.Add(preset);
            }
            Write(presets.ToArray());
        }
    }

    public void Delete(string name)
    {
        name = PinNames.Normalize(name, false);
        lock (gate)
        {
            var presets = Load().ToList();
            if (presets.RemoveAll(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) > 0) Write(presets.ToArray());
        }
    }

    private void Write(PinLayoutPreset[] presets)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Manifest(1, presets), Options);
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("布局预设超过128 KiB上限。");
        CheckPath(); Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        string temporary = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { file.Write(bytes); file.Flush(true); }
            File.Move(temporary, filePath, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private void CheckPath()
    {
        for (string? current = filePath; current is not null; current = Path.GetDirectoryName(current))
            if ((Directory.Exists(current) || File.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("布局预设路径不能经过链接或联接点。");
    }
}
