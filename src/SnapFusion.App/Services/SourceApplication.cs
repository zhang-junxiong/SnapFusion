using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace SnapFusion.App.Services;

internal static class SourceApplication
{
    internal static string? TryGetForegroundName()
    {
        try
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint id);
            if (id == 0 || id == Environment.ProcessId) return null;
            using var process = Process.GetProcessById(checked((int)id));
            string? path = process.MainModule?.FileName;
            return NormalizeName(path is null ? null : Path.GetFileName(path));
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return null; }
    }

    internal static string? NormalizeName(string? value) =>
        value is null || value.Length > 128 || !value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
        value.Trim() != value || value.Any(c => char.IsControl(c) || c is '/' or '\\' or ':') ? null : value;

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
