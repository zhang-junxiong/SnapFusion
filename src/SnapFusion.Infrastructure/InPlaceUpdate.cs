using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("SnapFusion.Tests.Unit")]

namespace SnapFusion.Infrastructure;

public static class InPlaceUpdate
{
    internal const string Helper = "SnapFusion.UpdateHelper.exe";
    private const string AppName = "SnapFusion.exe";

    public static Task<PreparedUpdate> PrepareAsync(string zipPath, UpdatePackage release, CancellationToken token)
    {
        string exe = Environment.ProcessPath ?? throw new IOException("无法确定当前程序目录。");
        if (!string.Equals(Path.GetFileName(exe), AppName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请从 SnapFusion 桌面程序启动更新。");
        return PrepareAsync(zipPath, release, Path.GetDirectoryName(exe)!, token);
    }

    public static Task<PreparedUpdate> PrepareAsync(string zipPath, UpdatePackage release, string applicationDirectory, CancellationToken token) =>
        Task.Run(() => Prepare(zipPath, release, applicationDirectory, token), token);

    private static PreparedUpdate Prepare(string zipPath, UpdatePackage release, string applicationDirectory, CancellationToken token)
    {
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(applicationDirectory));
        if (Path.GetPathRoot(target) == target || !File.Exists(Path.Combine(target, AppName)) ||
            !File.Exists(Path.Combine(target, "SnapFusion.dll")))
            throw new InvalidDataException("选择的目录不是 SnapFusion 程序目录。");
        EnsureRegularPath(target);
        var next = UpdateVersion.Parse(release.Version) ?? throw new InvalidDataException("更新版本无效。");
        var current = ReadVersion(Path.Combine(target, AppName));
        if (current == null || next.CompareTo(current) <= 0)
            throw new InvalidDataException("更新版本必须高于已安装版本。");
        CleanupCompletedStages(target);
        string stage = Path.Combine(target, ".snapfusion-update-" + Guid.NewGuid().ToString("N"));
        using var archiveFile = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (archiveFile.Length != release.Size || release.Size <= 0 || release.Size > GitHubUpdateClient.MaximumPackageBytes)
            throw new InvalidDataException("更新包大小与发布信息不一致。");
        using (var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            byte[] block = new byte[131072];
            int size;
            while ((size = archiveFile.Read(block)) > 0)
            {
                token.ThrowIfCancellationRequested();
                digest.AppendData(block, 0, size);
            }
            if (!Convert.ToHexString(digest.GetHashAndReset()).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新包 SHA256 校验失败。");
        }
        archiveFile.Position = 0;
        token.ThrowIfCancellationRequested();
        // Check write access before the user quits. A user-writable helper must never request elevation.
        try { Directory.CreateDirectory(stage); }
        catch (UnauthorizedAccessException ex)
        {
            throw new UnauthorizedAccessException("当前账户没有此安装目录的写入权限。请由有权限的账户更新。", ex);
        }
        try
        {
            using var archive = new ZipArchive(archiveFile, ZipArchiveMode.Read, true);
            string payload = Directory.CreateDirectory(Path.Combine(stage, "payload")).FullName;
            Extract(archive, payload, token);
            if (!File.Exists(Path.Combine(payload, "SnapFusion.dll")) ||
                !File.Exists(Path.Combine(payload, AppName)) || ReadVersion(Path.Combine(payload, AppName)) != next)
                throw new InvalidDataException("程序文件或版本与发布信息不一致。");

            // Keep the current protocol runner when possible. Migration uses the first verified runner.
            string runner = Path.Combine(target, Helper);
            if (!File.Exists(runner)) runner = Path.Combine(payload, Helper);
            EnsureRegularPath(runner);
            File.Copy(runner, Path.Combine(stage, Helper));
            token.ThrowIfCancellationRequested();
            return new PreparedUpdate(stage);
        }
        catch { DeleteOwnedStage(stage); throw; }
    }

    private static UpdateVersion? ReadVersion(string exe) =>
        UpdateVersion.Parse(FileVersionInfo.GetVersionInfo(exe).ProductVersion ?? "");

    internal static void Extract(ZipArchive archive, string payload, CancellationToken token)
    {
        const long maxUnpacked = 2L * 1024 * 1024 * 1024;
        if (archive.Entries.Count is 0 or > 20000) throw new InvalidDataException("更新包文件数量异常。");
        long remaining = maxUnpacked;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var buffer = new byte[131072];
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            string name = entry.FullName.Replace('\\', '/');
            bool directory = name.EndsWith('/');
            if (directory) name = name[..^1];
            string[] parts = name.Split('/');
            if (parts.Any(InvalidPart) || parts[0].StartsWith(".snapfusion-update", StringComparison.OrdinalIgnoreCase) ||
                !names.Add(name) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 || entry.Length > remaining)
                throw new InvalidDataException("更新包包含无效路径或超出大小限制。");
            string output = Path.Combine(payload, Path.Combine(parts));
            if (directory)
            {
                if (entry.Length != 0) throw new InvalidDataException("更新包目录格式错误。");
                Directory.CreateDirectory(output);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            using var source = entry.Open();
            using var dest = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            long bytes = 0;
            int read;
            while ((read = source.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                if (bytes + read > entry.Length) throw new InvalidDataException("解包大小与文件记录不一致。");
                dest.Write(buffer, 0, read);
                bytes += read;
            }
            if (bytes != entry.Length) throw new InvalidDataException("更新文件不完整。");
            remaining -= bytes;
        }
    }

    internal static bool InvalidPart(string part)
    {
        if (part.Length == 0 || part.Length > 255 || part.EndsWith('.') || part.EndsWith(' ') ||
            part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Contains(':')) return true;
        string stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
            && "0123456789¹²³".Contains(stem[3]));
    }

    internal static void EnsureRegularPath(string path)
    {
        for (string? part = Path.GetFullPath(path); part is not null; part = Path.GetDirectoryName(part))
            if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("更新目录包含重解析点。");
    }

    private static void CleanupCompletedStages(string target)
    {
        foreach (string directory in Directory.EnumerateDirectories(target, ".snapfusion-update-*"))
        {
            string suffix = Path.GetFileName(directory)[".snapfusion-update-".Length..];
            if (!Guid.TryParseExact(suffix, "N", out _)) continue;
            try
            {
                EnsureRegularPath(directory);
                string marker = Path.Combine(directory, "cleanup.done");
                if (!File.Exists(marker)) continue;
                EnsureRegularPath(marker);
                if (new FileInfo(marker).Length != 17 || File.ReadAllText(marker) != "SnapFusion update") continue;
                var files = Directory.GetFileSystemEntries(directory);
                if (files.Any(file => Path.GetFileName(file) is not (Helper or "cleanup.done" or "transaction.rolledback" or "transaction.committed") ||
                    (File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)) continue;
                File.Delete(Path.Combine(directory, Helper)); // May still be running.
                foreach (string file in files) File.Delete(file);
                Directory.Delete(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
    }

    internal static void DeleteOwnedStage(string path)
    {
        // Only called on this invocation's random staging directory, before hand-off.
        try { EnsureRegularPath(path); Directory.Delete(path, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    public static string? ReadLastFailure()
    {
        try
        {
            string root = Path.GetDirectoryName(Environment.ProcessPath!)!;
            string file = Path.Combine(root, ".snapfusion-update-error.txt");
            if (!File.Exists(file) || new FileInfo(file).Length > 8192) return null;
            EnsureRegularPath(file);
            return File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }
}

public sealed class PreparedUpdate : IDisposable
{
    private string? stage;
    internal PreparedUpdate(string stage) => this.stage = stage;

    public async Task StartAsync(CancellationToken token)
    {
        string path = stage ?? throw new InvalidOperationException("更新已经提交或取消。");
        using var current = Process.GetCurrentProcess();
        var launch = new ProcessStartInfo(Path.Combine(path, InPlaceUpdate.Helper))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, WorkingDirectory = path
        };
        launch.ArgumentList.Add("--apply");
        launch.ArgumentList.Add(current.Id.ToString(CultureInfo.InvariantCulture));
        launch.ArgumentList.Add(current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
        using var process = Process.Start(launch) ?? throw new IOException("无法启动更新助手。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            string? ready = await process.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            if (ready != "READY")
                throw new IOException("更新助手未能准备就绪，请检查是否有另一个更新或文件占用。");
            token.ThrowIfCancellationRequested();
            await process.StandardInput.WriteLineAsync("COMMIT").ConfigureAwait(false);
            process.StandardInput.Close();
            // The helper now owns the stage and is waiting for this process.
            stage = null;
        }
        catch
        {
            try
            {
                process.StandardInput.Close();
                if (!process.WaitForExit(1000)) process.Kill();
                process.WaitForExit(1000);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { }
            throw;
        }
    }

    public void Dispose()
    {
        if (stage is { } owned) InPlaceUpdate.DeleteOwnedStage(owned);
        stage = null;
    }
}
