using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SnapFusion.Infrastructure;

public interface IStartupStore
{
    string? ReadCommand();
    void WriteCommand(string? command);
}

/// <summary>Caller owns the settings transaction and restores the captured command on failure.</summary>
public sealed class StartupRegistration(IStartupStore store)
{
    public string? CaptureState() => store.ReadCommand();
    public void RestoreState(string? command) => store.WriteCommand(command);

    public void SetEnabled(bool enabled, string executablePath)
    {
        if (!enabled) { store.WriteCommand(null); return; }
        if (string.IsNullOrWhiteSpace(executablePath) || !Path.IsPathFullyQualified(executablePath) ||
            executablePath.Any(character => character is '"' or '\r' or '\n' or '\0') ||
            !string.Equals(Path.GetExtension(executablePath), ".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("启动文件必须为完整的可执行文件路径。", nameof(executablePath));
        string command = "\"" + Path.GetFullPath(executablePath) + "\"";
        if (command.Length > 260) throw new ArgumentException("启动命令超过 Windows 的长度限制。", nameof(executablePath));
        store.WriteCommand(command);
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsCurrentUserStartupStore : IStartupStore
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "SnapFusion";
    public string? ReadCommand()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: false);
        object? value = key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is null) return null;
        if (value is not string command || key!.GetValueKind(ValueName) != RegistryValueKind.String)
            throw new InvalidDataException("现有启动项不是受支持的字符串，未修改。");
        return command;
    }
    public void WriteCommand(string? command)
    {
        if (command is null)
        {
            using var existing = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
            existing?.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
        key.SetValue(ValueName, command, RegistryValueKind.String);
    }
}
