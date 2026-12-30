using System.Text.Json;
using System.Text.Json.Nodes;

namespace SnapFusion.Infrastructure;

/// <summary>Only explicitly portable fields cross machines. Machine permissions and storage policy never do.</summary>
public static class PortableSettings
{
    private const int MaxBytes = 64 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, MaxDepth = 8 };

    private static readonly (string Field, string Label)[] Keys =
    [
        ("capture", "截图"), ("quickCopy", "快截复制"), ("quickText", "框选提字"),
        ("pinVisibility", "贴图显示"), ("pinTopmost", "贴图置顶"), ("pinRecover", "退出穿透"), ("clipboardPin", "剪贴板贴图")
    ];

    private static readonly Dictionary<string,string> Groups = MakeGroups();
    private static Dictionary<string,string> MakeGroups()
    {
        var fields = new Dictionary<string,string>(StringComparer.Ordinal)
        {
            ["snapToEdges"]="边缘吸附", ["trayCapture"]="托盘截图方式", ["includeWindowBorders"]="窗口边框", ["magnifierScale"]="放大镜倍率",
            ["captureAspectWidth"]="固定比例", ["captureAspectHeight"]="固定比例", ["autoNumberFiles"]="文件编号",
            ["language"]="界面语言", ["theme"]="外观", ["quickAnnotationColor"]="标注颜色", ["quickAnnotationWidth"]="标注线宽",
            ["quickToolbarPinnedTools"]="快捷工具栏"
        };
        foreach (var edge in new[] { "Left","Right","Top","Bottom" }) fields["windowShadow" + edge] = "窗口阴影";
        foreach (var (key,label) in Keys)
            foreach (var suffix in new[] {"HotkeyEnabled","Modifiers","Key"}) fields[key + suffix] = label + "快捷键";
        return fields;
    }

    private static JsonObject Node(AppSettings settings) => JsonSerializer.SerializeToNode(settings, Options)!.AsObject();

    public static byte[] Export(AppSettings settings)
    {
        settings.Validate();
        var data = Node(settings);
        var portable = new JsonObject { ["schemaVersion"] = AppSettings.CurrentSchemaVersion };
        foreach (var field in Groups.Keys) portable[field] = data[field]?.DeepClone();
        return JsonSerializer.SerializeToUtf8Bytes(portable, Options);
    }

    public static AppSettings Import(ReadOnlyMemory<byte> data, AppSettings current)
    {
        if (data.Length is 0 or > MaxBytes) throw new InvalidDataException("设置文件为空或超过 64 KiB。");
        if (data.Span.StartsWith(System.Text.Encoding.UTF8.Preamble)) data = data[3..];
        using var document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 8 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion",out var schema) ||
            schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) ||
            version is < 1 or > AppSettings.CurrentSchemaVersion) throw new InvalidDataException("无法导入这个配置版本。");
        var result = Node(current);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int count = 0;
        foreach (var property in root.EnumerateObject())
        {
            string name = property.Name;
            if (!seen.Add(name) || !result.ContainsKey(name)) throw new InvalidDataException("配置有重复或不支持的字段。");
            if (!Groups.ContainsKey(name)) continue;
            if (version == 1 && name is not ("captureHotkeyEnabled" or "captureKey" or "captureModifiers" or
                "includeWindowBorders" or "magnifierScale")) continue;
            result[name] = JsonNode.Parse(property.Value.GetRawText());
            count++;
        }
        if (count == 0) throw new InvalidDataException("没有可以迁移的设置。");
        var settings = result.Deserialize<AppSettings>(Options) ?? throw new InvalidDataException("无效设置。");
        settings.Validate();
        if (settings.Theme is not ("Light" or "Dark" or "System") ||
            (settings.QuickAnnotationColor is { } color && (color.Length != 7 || color[0]!='#' || !color.Skip(1).All(char.IsAsciiHexDigit))) ||
            (settings.QuickAnnotationWidth is < 1 or > 64) ||
            (settings.QuickToolbarPinnedTools is { } tools && (tools.Length > 160 ||
                tools.Split(',',StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(s =>
                    s is not ("Select" or "Rectangle" or "Ellipse" or "Arrow" or "Pen" or "Text" or "Mosaic" or "Range" or "Number" or "Highlighter")))))
            throw new InvalidDataException("外观或快捷标注参数无效。");
        return settings;
    }

    public static string[] Changes(AppSettings current, AppSettings next)
    {
        var a = Node(current); var b = Node(next);
        return Groups.Where(kv => !JsonNode.DeepEquals(a[kv.Key], b[kv.Key]))
            .Select(kv => kv.Value).Distinct().ToArray();
    }

    public static AppSettings Read(string path, AppSettings current)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is 0 or > MaxBytes) throw new InvalidDataException("设置文件为空或超过 64 KiB。");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return Import(bytes,current);
    }

    // Persist the previous settings before the hotkey/config transaction begins. If the
    // transaction is rejected, keep the last successful import's restore point usable.
    public static async Task<string?> ApplyWithBackupAsync(string backup, AppSettings current, Func<Task<string?>> apply)
    {
        string previous = backup + "." + Guid.NewGuid().ToString("N") + ".previous";
        await Task.Run(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(backup))!);
            if (!File.Exists(backup)) { Write(backup,current); return; }
            string staged = previous + ".new";
            Write(staged,current);
            try { File.Replace(staged,backup,previous); }
            finally { File.Delete(staged); }
        });
        bool committed = false;
        try
        {
            var error = await apply();
            committed = error is null;
            return error;
        }
        finally
        {
            if (File.Exists(previous))
            {
                if (!committed) File.Move(previous,backup,true);
                else
                {
                    try { File.Delete(previous); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Already committed. */ }
                }
            }
        }
    }

    public static void Write(string path, AppSettings settings, bool replaceBackup = false)
    {
        string full = Path.GetFullPath(path);
        var bytes = Export(settings);
        string tmp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var file = new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            try { file.Write(bytes); file.Flush(true); }
            catch { file.Dispose(); File.Delete(tmp); throw; }
        }
        try { File.Move(tmp, full, replaceBackup); }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
