using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnapFusion.Infrastructure;

[JsonConverter(typeof(JsonStringEnumConverter<TrayCaptureMode>))]
public enum TrayCaptureMode { Copy, Annotate }

public sealed record AppSettings
{
    public const int CurrentSchemaVersion = 2;
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public bool CaptureHotkeyEnabled { get; init; } = true;
    public uint CaptureModifiers { get; init; } = 6;
    public uint CaptureKey { get; init; } = 0x41;
    public TrayCaptureMode? TrayCapture { get; init; }
    public bool IncludeWindowBorders { get; init; }
    public bool SnapToEdges { get; init; }
    public int WindowShadowLeft { get; init; }
    public int WindowShadowTop { get; init; }
    public int WindowShadowRight { get; init; }
    public int WindowShadowBottom { get; init; }
    public int MagnifierScale { get; init; } = 8;
    public int CaptureAspectWidth { get; init; } = 1;
    public int CaptureAspectHeight { get; init; } = 1;
    public bool PinVisibilityHotkeyEnabled { get; init; } = true;
    public uint PinVisibilityModifiers { get; init; } = 7;
    public uint PinVisibilityKey { get; init; } = 0x50;
    public bool PinTopmostHotkeyEnabled { get; init; } = true;
    public uint PinTopmostModifiers { get; init; } = 7;
    public uint PinTopmostKey { get; init; } = 0x54;
    public bool PinRecoverHotkeyEnabled { get; init; } = true;
    public uint PinRecoverModifiers { get; init; } = 7;
    public uint PinRecoverKey { get; init; } = 0x7A;
    public bool ClipboardPinHotkeyEnabled { get; init; }
    public uint ClipboardPinModifiers { get; init; } = 6;
    public uint ClipboardPinKey { get; init; } = 0x50;
    public bool QuickTextHotkeyEnabled { get; init; }
    public uint QuickTextModifiers { get; init; } = 3;
    public uint QuickTextKey { get; init; } = 0x4F;
    public bool QuickCopyHotkeyEnabled { get; init; }
    public uint QuickCopyModifiers { get; init; } = 6;
    public uint QuickCopyKey { get; init; } = 0x51;
    public bool HistoryEnabled { get; init; } = true;
    public bool SensitiveMode { get; init; }
    public bool HistoryOcrIndexEnabled { get; init; }
    public int HistoryMaxMiB { get; init; } = 2048;
    public bool RestorePins { get; init; }
    public bool StartupEnabled { get; init; }
    public bool SourceAppEnabled { get; init; }
    public bool AutoNumberFiles { get; init; }
    public string Language { get; init; } = "zh-CN";
    public string Theme { get; init; } = "Light";
    public string? QuickAnnotationColor { get; init; }
    public double? QuickAnnotationWidth { get; init; }
    public string? QuickToolbarPinnedTools { get; init; }

    public void Validate()
    {
        if (Language is not ("zh-CN" or "zh-TW" or "en-US")) throw new InvalidDataException("不支持的界面语言。");
        if (TrayCapture is { } mode && !Enum.IsDefined(mode)) throw new InvalidDataException("托盘截图方式无效。");
        if (SchemaVersion != CurrentSchemaVersion) throw new InvalidDataException("不支持的配置版本。");
        if (MagnifierScale is < 2 or > 16) throw new InvalidDataException("放大镜倍率应为 2–16。");
        if (WindowShadowLeft is < 0 or > 512 || WindowShadowTop is < 0 or > 512 ||
            WindowShadowRight is < 0 or > 512 || WindowShadowBottom is < 0 or > 512)
            throw new InvalidDataException("窗口阴影边缘的外扩应为 0–512 物理像素。");
        if (CaptureAspectWidth is < 1 or > 1000 || CaptureAspectHeight is < 1 or > 1000)
            throw new InvalidDataException("截图固定比例的宽和高应为 1–1000 的整数。");
        if (HistoryMaxMiB is < 128 or > 10240) throw new InvalidDataException("历史容量应为 128–10240 MiB。");
        var combinations = new HashSet<(uint Modifiers, uint Key)>();
        ValidateHotkey("截图", CaptureHotkeyEnabled, CaptureModifiers, CaptureKey, combinations);
        ValidateHotkey("贴图显示/隐藏", PinVisibilityHotkeyEnabled, PinVisibilityModifiers, PinVisibilityKey, combinations);
        ValidateHotkey("贴图置顶", PinTopmostHotkeyEnabled, PinTopmostModifiers, PinTopmostKey, combinations);
        ValidateHotkey("贴图退出穿透", PinRecoverHotkeyEnabled, PinRecoverModifiers, PinRecoverKey, combinations);
        ValidateHotkey("剪贴板贴图", ClipboardPinHotkeyEnabled, ClipboardPinModifiers, ClipboardPinKey, combinations);
        ValidateHotkey("框选提字", QuickTextHotkeyEnabled, QuickTextModifiers, QuickTextKey, combinations);
        ValidateHotkey("快截复制", QuickCopyHotkeyEnabled, QuickCopyModifiers, QuickCopyKey, combinations);
    }

    private static void ValidateHotkey(string label, bool enabled, uint modifiers, uint key,
        HashSet<(uint Modifiers, uint Key)> combinations)
    {
        if ((modifiers & ~15u) != 0 || key is 0 or 0x7B or > 254)
            throw new InvalidDataException($"{label}快捷键无效；F12 为系统保留键。");
        if (enabled && !combinations.Add((modifiers, key)))
            throw new InvalidDataException($"{label}与另一个已启用的快捷键重复，请选择不同组合。");
    }
}

public sealed record SettingsLoadResult(AppSettings Settings, string? WarningCode, bool IsReadOnly = false);

/// <summary>Versioned, bounded configuration. Backups never receive an unreadable primary file.</summary>
public sealed class AppSettingsStore(string path)
{
    private const int MaximumFileBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 16
    };
    private readonly object gate = new();
    public bool IsReadOnly { get; private set; }

    public SettingsLoadResult Load()
    {
        lock (gate)
        {
            IsReadOnly = false;
            if (!File.Exists(path) && !File.Exists(path + ".bak")) return new(new AppSettings(), null);
            try
            {
                var (settings, migrated) = Read(path);
                if (migrated)
                {
                    try { SaveCore(settings); }
                    catch (Exception error) when (IsStorageError(error)) { return new(settings, "CONFIG_MIGRATION_SAVE_FAILED"); }
                }
                return new(settings, migrated ? "CONFIG_MIGRATED" : null);
            }
            catch (FutureConfigurationException)
            {
                IsReadOnly = true;
                return new(new AppSettings(), "CONFIG_NEWER_VERSION", true);
            }
            catch (Exception error) when (IsStorageError(error))
            {
                try
                {
                    var (backup, _) = Read(path + ".bak");
                    try
                    {
                        PreserveInvalidPrimary();
                        WriteAtomic(backup, backupPrevious: false);
                        return new(backup, "CONFIG_BACKUP_RECOVERED");
                    }
                    catch (Exception recoveryError) when (IsStorageError(recoveryError))
                    {
                        return new(backup, "CONFIG_BACKUP_RECOVERY_SAVE_FAILED");
                    }
                }
                catch (FutureConfigurationException)
                {
                    IsReadOnly = true;
                    return new(new AppSettings(), "CONFIG_BACKUP_NEWER_VERSION", true);
                }
                catch (Exception backupError) when (IsStorageError(backupError))
                {
                    // Do not alter bad files when there is no valid recovery source.
                    return new(new AppSettings(), "CONFIG_READ_FAILED");
                }
            }
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (gate) SaveCore(settings);
    }

    private void SaveCore(AppSettings settings)
    {
        if (IsReadOnly) throw new InvalidOperationException("配置由更新版本创建，当前版本仅可读取，不会覆盖。");
        settings.Validate();
        bool backupPrevious = false;
        if (File.Exists(path))
        {
            try { Read(path); backupPrevious = true; }
            catch (FutureConfigurationException)
            {
                IsReadOnly = true;
                throw new InvalidOperationException("配置由更新版本创建，当前版本仅可读取，不会覆盖。");
            }
            catch (Exception error) when (error is JsonException or InvalidDataException)
            {
                PreserveInvalidPrimary();
            }
        }
        WriteAtomic(settings, backupPrevious);
    }

    private static (AppSettings Settings, bool Migrated) Read(string source)
    {
        using var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaximumFileBytes) throw new InvalidDataException("配置文件过大。");
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 16 });
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("schemaVersion", out var schema) ||
            schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int version))
            throw new InvalidDataException("缺少配置版本。");
        if (version > AppSettings.CurrentSchemaVersion) throw new FutureConfigurationException();
        if (version < 1) throw new InvalidDataException("不支持的配置版本。");
        var settings = document.RootElement.Deserialize<AppSettings>(JsonOptions) ?? throw new InvalidDataException("配置为空。");
        if (version == 1)
        {
            // Version 1 had only capture settings. Do not import later fields from that schema.
            settings = new AppSettings
            {
                CaptureHotkeyEnabled = settings.CaptureHotkeyEnabled, CaptureModifiers = settings.CaptureModifiers,
                CaptureKey = settings.CaptureKey, IncludeWindowBorders = settings.IncludeWindowBorders,
                MagnifierScale = settings.MagnifierScale
            };
        }
        settings.Validate();
        return (settings, version == 1);
    }

    private void PreserveInvalidPrimary()
    {
        if (!File.Exists(path)) return;
        string archive = path + ".corrupt." + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff") + "." + Guid.NewGuid().ToString("N");
        // Copy before replacement: failure to preserve evidence must prevent replacement.
        File.Copy(path, archive, overwrite: false);
    }

    private void WriteAtomic(AppSettings settings, bool backupPrevious)
    {
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        string temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, settings, JsonOptions);
                stream.Flush(true);
            }
            if (File.Exists(fullPath)) File.Replace(temporary, fullPath, backupPrevious ? fullPath + ".bak" : null);
            else File.Move(temporary, fullPath);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool IsStorageError(Exception error) => error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException;
    private sealed class FutureConfigurationException : Exception { }
}
