using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SnapFusion.Infrastructure;

namespace SnapFusion.LegacyUpgrade;

internal sealed record LegacyInstallation(string Exe, UpdateVersion Version)
{
    internal string Directory => Path.GetDirectoryName(Exe)!;

    internal static LegacyInstallation Read(string exe)
    {
        exe = Path.GetFullPath(exe);
        string root = Path.GetDirectoryName(exe) ?? throw InvalidSelection();
        if (!Path.GetFileName(exe).Equals("SnapFusion.exe", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(exe) || !File.Exists(Path.Combine(root, "SnapFusion.runtimeconfig.json")) ||
            !File.Exists(Path.Combine(root, "SnapFusion.deps.json"))) throw InvalidSelection();

        var info = FileVersionInfo.GetVersionInfo(exe);
        var version = UpdateVersion.Parse(info.ProductVersion ?? "");
        if (version is null || info.ProductName != "SnapFusion" ||
            AssemblyName.GetAssemblyName(Path.Combine(root, "SnapFusion.dll")).Name != "SnapFusion")
            throw InvalidSelection();
        return new(exe, version);
    }

    static InvalidDataException InvalidSelection() => new("请选择旧版程序目录中的 SnapFusion.exe。");

    internal static LegacyInstallation? Find()
    {
        using var current = Process.GetCurrentProcess();
        using var identity = WindowsIdentity.GetCurrent();
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcessesByName("SnapFusion"))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId == current.SessionId && IsOwner(process, identity.User) &&
                        process.MainModule?.FileName is { } path) candidates.Add(path);
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or UnauthorizedAccessException) { }
            }
        }
        if (candidates.Count > 1) return null;
        if (candidates.Count == 0)
        {
            const string uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{A7E1C4F2-3B6D-4C58-9E71-2D5A8B0F6C34}_is1";
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var hive = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view);
                using var key = hive.OpenSubKey(uninstall);
                if (key?.GetValue("InstallLocation") is string location && Path.IsPathFullyQualified(location))
                    candidates.Add(Path.Combine(location, "SnapFusion.exe"));
            }
            if (candidates.Count == 0) candidates.Add(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "SnapFusion", "SnapFusion.exe"));
        }
        foreach (string path in candidates)
            try { return Read(path); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or BadImageFormatException) { }
        return null;
    }

    internal bool IsRunning()
    {
        using var current = Process.GetCurrentProcess();
        using var identity = WindowsIdentity.GetCurrent();
        foreach (string name in new[] { "SnapFusion", "SnapFusion.Worker", "SnapFusion.Recording.Worker" })
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                foreach (var process in processes)
                    try
                    {
                        if (name == "SnapFusion" && process.SessionId == current.SessionId && IsOwner(process, identity.User)) return true;
                        if (process.MainModule?.FileName is { } path &&
                            Path.GetFullPath(path).StartsWith(Directory + Path.DirectorySeparatorChar,
                                StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch (Exception e) when (e is Win32Exception or InvalidOperationException or UnauthorizedAccessException) { }
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }
        return false;
    }

    static bool IsOwner(Process process, SecurityIdentifier? sid)
    {
        if (sid is null || !OpenProcessToken(process.Handle, 0x0008, out var token)) return false;
        using (token)
        using (var owner = new WindowsIdentity(token.DangerousGetHandle())) return owner.User is { } processSid && sid.Equals(processSid);
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);
}