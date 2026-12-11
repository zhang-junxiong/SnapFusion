using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SnapFusion.App.Services;

internal enum WindowDetection { Controls, Window, Manual }

internal sealed class WindowDetectionRules(string? directory)
{
    private readonly object sync = new();
    private readonly string? path = directory is null ? null : Path.Combine(directory, "window-detection.json");
    private Dictionary<string, WindowDetection>? rules;
    private bool loadFailed;

    // Only explicit Shift+F3 choices are saved. Paths, HWNDs, titles and text never
    // enter this file. No process lookup is needed until a user has saved a rule.
    internal bool HasRules { get { lock (sync) return Read().Count != 0; } }

    internal WindowDetection For(string? application)
    {
        lock (sync) return application is not null && Read().TryGetValue(application, out var value)
            ? value : WindowDetection.Controls;
    }

    internal void Remember(string application, WindowDetection mode)
    {
        if (SourceApplication.NormalizeName(application) is null || !Enum.IsDefined(mode))
            throw new ArgumentException("无效的窗口识别偏好。");
        lock (sync)
        {
            var previous = Read();
            if (loadFailed) throw new IOException("无法读取已有窗口识别偏好。");
            var next = new Dictionary<string, WindowDetection>(previous, StringComparer.OrdinalIgnoreCase);
            if (mode == WindowDetection.Controls) next.Remove(application);
            else next[application] = mode;
            if (next.Count > 256) throw new InvalidOperationException("最多记住 256 个程序，可先清除不再使用的偏好。");
            if (path is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        JsonSerializer.Serialize(output, next);
                        output.Flush(true);
                    }
                    File.Move(temporary, path, true);
                }
                finally { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            }
            rules = next;
        }
    }

    private Dictionary<string, WindowDetection> Read()
    {
        if (rules is not null) return rules;
        var result = new Dictionary<string, WindowDetection>(StringComparer.OrdinalIgnoreCase);
        if (path is not null)
        {
            try
            {
                using var input = File.OpenRead(path);
                if (input.Length > 256 * 1024) throw new InvalidDataException();
                var entries = JsonSerializer.Deserialize<Dictionary<string, WindowDetection>>(input);
                if (entries is null || entries.Count > 256) throw new InvalidDataException();
                foreach (var (name, mode) in entries)
                {
                    if (SourceApplication.NormalizeName(name) is null || !Enum.IsDefined(mode)) throw new InvalidDataException();
                    result.Add(name, mode);
                }
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                result.Clear();
                loadFailed = true;
            }
        }
        return rules = result;
    }

    internal static (uint Id, string? Name) GetApplication(nint window, (uint Id, string? Name) cached = default)
    {
        GetWindowThreadProcessId(window, out uint id);
        if (id == 0 || id == Environment.ProcessId) return default;
        if (cached.Id == id) return cached;
        try
        {
            using var process = Process.GetProcessById(checked((int)id));
            return (id, SourceApplication.NormalizeName(process.ProcessName + ".exe"));
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException or OverflowException)
        { return (id, null); }
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
}
