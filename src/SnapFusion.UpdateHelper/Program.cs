using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;

namespace SnapFusion.UpdateHelper
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            int pid;
            long ticks;
            if (args.Length != 3 || args[0] != "--apply" || !int.TryParse(args[1], out pid) ||
                !long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out ticks)) return 2;
            string staging = Path.GetDirectoryName(typeof(Program).Assembly.Location);
            string target = Path.GetDirectoryName(staging);
            if (!Regex.IsMatch(Path.GetFileName(staging), @"^\.snapfusion-update-[0-9a-f]{32}$") ||
                !File.Exists(Path.Combine(target, "SnapFusion.exe")) || !Directory.Exists(Path.Combine(staging, "payload"))) return 2;
            try
            {
                CheckAncestors(staging);
                string lockPath = Path.Combine(target, ".snapfusion-update.lock");
                if (File.Exists(lockPath)) CheckAncestors(lockPath);
                using (var owner = Process.GetProcessById(pid))
                using (var mutex = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                    1, FileOptions.DeleteOnClose))
                {
                    if (owner.StartTime.ToUniversalTime().Ticks != ticks) return 2;
                    string ownerPath = owner.MainModule.FileName;
                    bool bootstrap = Regex.IsMatch(Path.GetFileName(ownerPath),
                        @"^SnapFusion-1\.0\.2-ux\.8-win-x64-upgrade(?: \([0-9]+\))?\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    if (!bootstrap && !SamePath(ownerPath, Path.Combine(target, "SnapFusion.exe"))) return 2;
                    if (HasTargetMain(target, owner.Id) || (bootstrap && HasMainInstanceInSession(owner.Id))) return 3;
                    Console.Out.WriteLine("READY");
                    Console.Out.Flush();
                    if (Console.In.ReadLine() != "COMMIT") return 3;
                    if (!owner.WaitForExit(60000))
                    {
                        Report(target, "旧程序未能及时退出，本次更新已取消。");
                        CleanupPayload(staging);
                        return 3;
                    }
                    return ApplyAndRestart(target, staging);
                }
            }
            catch (Exception ex)
            {
                try { Console.Error.WriteLine(ex.Message); } catch (IOException) { }
                return 4;
            }
        }

        private static int ApplyAndRestart(string target, string staging)
        {
            bool recoveryFinished = false;
            bool applied = false;
            bool newAppStarted = false;
            try
            {
                if (HasTargetMain(target, -1)) throw new IOException("请退出已运行的 SnapFusion 后重试。");
                var wait = Stopwatch.StartNew();
                while (HasTargetWorker(target) && wait.Elapsed < TimeSpan.FromSeconds(15)) Thread.Sleep(200);
                if (HasTargetWorker(target)) throw new IOException("截图或录制进程仍在运行。");
                UpdateTransaction.RecoverPending(target, staging);
                recoveryFinished = true;
                UpdateTransaction.Apply(target, staging);
                applied = true;
                using (var app = StartApp(target))
                {
                    if (app.WaitForExit(3000)) throw new IOException("新版本启动后提前退出。");
                    newAppStarted = true;
                }
                UpdateTransaction.Commit(target, staging);
                ClearFailure(target);
                CleanupPayload(staging);
                return 0;
            }
            catch (Exception ex)
            {
                // If the new app is already running, its files are in use. Leave a pending journal intact.
                if (newAppStarted)
                {
                    Report(target, "新版本已经启动，提交更新记录时遇到问题。下次更新会检查该记录。 " + ex.Message);
                    return 4;
                }
                if (!recoveryFinished || HasTargetMain(target, -1))
                {
                    Report(target, "更新未能继续。请先退出同目录运行的程序后重试。 " + ex.Message);
                    if (!File.Exists(Path.Combine(staging, "transaction.pending"))) CleanupPayload(staging);
                    if (!HasTargetMain(target, -1) && !Directory.GetDirectories(target, ".snapfusion-update-*")
                        .Any(s => File.Exists(Path.Combine(s, "transaction.pending"))))
                        using (StartApp(target)) { }
                    return 4;
                }
                try
                {
                    if (applied) UpdateTransaction.Rollback(target, staging);
                    if (File.Exists(Path.Combine(staging, "transaction.pending")))
                        throw new IOException("备份保存在 " + staging);
                    Report(target, "更新失败，已保留或恢复原版本。 " + ex.Message);
                    using (StartApp(target)) { }
                    CleanupPayload(staging);
                }
                catch (Exception recoveryError)
                {
                    Report(target, "更新未完成，请保留更新目录并重新运行升级工具。 " + recoveryError.Message);
                }
                return 4;
            }
        }

        private static Process StartApp(string target)
        {
            Process result = Process.Start(new ProcessStartInfo(Path.Combine(target, "SnapFusion.exe"))
            {
                UseShellExecute = false, WorkingDirectory = target
            });
            if (result == null) throw new IOException("无法启动 SnapFusion。");
            return result;
        }

        private static bool HasTargetMain(string target, int excludePid)
        {
            foreach (Process app in Process.GetProcessesByName("SnapFusion"))
            using (app)
            {
                try
                {
                    if (app.Id != excludePid && SamePath(app.MainModule.FileName, Path.Combine(target,"SnapFusion.exe"))) return true;
                }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
            }
            return false;
        }

        private static bool HasMainInstanceInSession(int excludePid)
        {
            int session;
            using (Process self = Process.GetCurrentProcess()) session = self.SessionId;
            foreach (Process app in Process.GetProcessesByName("SnapFusion"))
            using (app)
            {
                try { if (app.Id != excludePid && app.SessionId == session && !app.HasExited && SameUser(app.Id)) return true; }
                catch (InvalidOperationException) { }
            }
            return false;
        }

        // Only the current user's interactive instances participate in this handoff.
        private static bool SameUser(int pid)
        {
            var process = OpenProcess(0x1000, false, pid);
            if (process == IntPtr.Zero) return false;
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(process, 8, out token)) return false;
                using (var identity = new WindowsIdentity(token))
                using (var self = WindowsIdentity.GetCurrent())
                    return identity.User != null && identity.User.Equals(self.User);
            }
            finally { if (token != IntPtr.Zero) CloseHandle(token); CloseHandle(process); }
        }

        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

        private static bool HasTargetWorker(string target)
        {
            foreach (string name in new[] { "SnapFusion.Worker", "SnapFusion.Recording.Worker" })
            {
                foreach (Process candidate in Process.GetProcessesByName(name))
                using (candidate)
                {
                    try
                    {
                        string path = candidate.MainModule.FileName;
                        if (path.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
            return false;
        }

        private static bool SamePath(string a, string b)
        {
            return String.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }

        private static void CheckAncestors(string path)
        {
            for (string part = Path.GetFullPath(path); part != null; part = Path.GetDirectoryName(part))
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) throw new IOException("更新路径不能包含链接。");
        }

        private static void Report(string target, string message)
        {
            string file = Path.Combine(target, ".snapfusion-update-error.txt");
            string temp = Path.Combine(target, ".snapfusion-update-error-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllText(temp, message.Length > 1200 ? message.Substring(0, 1200) : message);
                if (File.Exists(file)) { CheckAncestors(file); File.Replace(temp, file, null); }
                else File.Move(temp, file);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally { try { File.Delete(temp); } catch (IOException) { } }
        }

        private static void ClearFailure(string target)
        {
            string file = Path.Combine(target, ".snapfusion-update-error.txt");
            try { if (File.Exists(file)) { CheckAncestors(file); File.Delete(file); } }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void CleanupPayload(string stage)
        {
            // The running helper itself cannot be unlinked on Windows; remove it on the next update.
            foreach (string name in new[] { "backup", "payload" })
            {
                string path = Path.Combine(stage, name);
                try { if (Directory.Exists(path)) DeleteTree(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            try { File.WriteAllText(Path.Combine(stage, "cleanup.done"), "SnapFusion update"); } catch (IOException) { }
        }

        private static void DeleteTree(string root)
        {
            CheckAncestors(root);
            foreach (string item in Directory.EnumerateFileSystemEntries(root))
            {
                var attributes = File.GetAttributes(item);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("更新临时目录包含链接。");
                if ((attributes & FileAttributes.Directory) != 0) DeleteTree(item);
                else File.Delete(item);
            }
            Directory.Delete(root);
        }
    }
}
