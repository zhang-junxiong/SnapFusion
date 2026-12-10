using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace SnapFusion.UpdateHelper
{
    // Compiled with the Windows .NET Framework compiler so it can run while every
    // file of the application's self-contained runtime is being replaced.
    internal static class UpdateTransaction
    {
        private const string Prefix = ".snapfusion-update-";
        private const string Pending = "transaction.pending";
        private const string Header = "SnapFusion file transaction 1";
        private const int MaxFiles = 20000;

        private sealed class Change
        {
            internal string Name = "";
            internal string Previous = "";
            internal string Next = "";
        }

        internal static void RecoverPending(string target, string currentStaging)
        {
            target = FullDirectory(target);
            currentStaging = ValidateStage(target, currentStaging);
            foreach (string other in Directory.GetDirectories(target, Prefix + "*"))
            {
                if (!IsStageName(Path.GetFileName(other)) ||
                    String.Equals(other, currentStaging, StringComparison.OrdinalIgnoreCase)) continue;
                // Never follow another directory's link to inspect a supposed transaction.
                if ((File.GetAttributes(other) & FileAttributes.ReparsePoint) != 0) continue;
                if (File.Exists(Path.Combine(other, Pending))) Rollback(target, other);
            }
        }

        internal static void Apply(string target, string staging)
        {
            target = FullDirectory(target);
            staging = ValidateStage(target, staging);
            string payload = Path.Combine(staging, "payload");
            string backup = Path.Combine(staging, "backup");
            CheckPath(payload);
            if (!Directory.Exists(payload) || Directory.Exists(backup) || File.Exists(Path.Combine(staging, Pending)))
                throw new IOException("Update staging is incomplete or already in use.");

            List<Change> plan = new List<Change>();
            int files = 0;
            BuildPlan(payload, payload, target, plan, ref files);
            if (files == 0) throw new InvalidDataException("The update has no files.");
            plan.Sort(delegate(Change left, Change right) { return StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name); });
            Directory.CreateDirectory(backup);
            WritePlan(staging, plan);
            try
            {
                foreach (Change change in plan)
                {
                    string next = CheckedChild(payload, change.Name);
                    string dest = CheckedChild(target, change.Name);
                    string old = CheckedChild(backup, change.Name);
                    Directory.CreateDirectory(Parent(dest));
                    if (change.Previous == "-")
                    {
                        RetrySharingViolation(delegate { File.Move(next, dest); });
                    }
                    else
                    {
                        Directory.CreateDirectory(Parent(old));
                        if (!SameHash(dest, change.Previous))
                            throw new IOException("An installed file changed during the update: " + change.Name);
                        RetrySharingViolation(delegate { File.Replace(next, dest, old, true); });
                    }
                }
            }
            catch (Exception applyError)
            {
                try { Rollback(target, staging); }
                catch (Exception rollbackError)
                {
                    throw new IOException("Update failed and the rollback is incomplete. Keep " + staging,
                        new AggregateException(applyError, rollbackError));
                }
                throw;
            }
        }

        internal static void Commit(string target, string staging)
        {
            staging = ValidateStage(FullDirectory(target), staging);
            File.Move(CheckedChild(staging, Pending), CheckedChild(staging, "transaction.committed"));
        }

        internal static void Rollback(string target, string staging)
        {
            target = FullDirectory(target);
            staging = ValidateStage(target, staging);
            string pending = CheckedChild(staging, Pending);
            if (!File.Exists(pending)) return;
            List<Change> plan = ReadPlan(pending);
            List<Exception> failures = new List<Exception>();
            for (int i = plan.Count - 1; i >= 0; i--)
            {
                try { Undo(target, staging, plan[i]); }
                catch (Exception error) { failures.Add(error); }
            }
            if (failures.Count != 0)
                throw new IOException("Some files could not be restored. Keep " + staging, new AggregateException(failures));
            File.Move(pending, CheckedChild(staging, "transaction.rolledback"));
        }

        private static void Undo(string target, string staging, Change change)
        {
            string dest = CheckedChild(target, change.Name);
            string old = CheckedChild(Path.Combine(staging, "backup"), change.Name);
            string next = CheckedChild(Path.Combine(staging, "payload"), change.Name);
            if (File.Exists(old))
            {
                if (!SameHash(old, change.Previous)) throw new InvalidDataException("Invalid backup: " + change.Name);
                if (!File.Exists(dest))
                    RetrySharingViolation(delegate { File.Move(old, dest); });
                else
                {
                    if (!SameHash(dest, change.Next)) throw new IOException("An updated file changed: " + change.Name);
                    RetrySharingViolation(delegate { File.Replace(old, dest, null, true); });
                }
                return;
            }
            // A staged file still present has never been moved. Do not touch a file
            // concurrently created by somebody else at its destination.
            if (File.Exists(next)) return;
            if (change.Previous == "-")
            {
                if (!File.Exists(dest)) return;
                if (!SameHash(dest, change.Next)) throw new IOException("An added file changed: " + change.Name);
                RetrySharingViolation(delegate { File.Move(dest, next); });
            }
            else if (!SameHash(dest, change.Previous))
                throw new IOException("Cannot confirm restoration of " + change.Name);
        }

        private static void BuildPlan(string payload, string directory, string target, List<Change> plan, ref int files)
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Linked update payload.");
                string name = path.Substring(payload.Length + 1);
                string dest = CheckedChild(target, name);
                if (name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(name, ".snapfusion-update.lock", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Reserved update path.");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (File.Exists(dest)) throw new IOException("Directory conflicts with an installed file: " + name);
                    BuildPlan(payload, path, target, plan, ref files);
                    continue;
                }
                if (++files > MaxFiles || Directory.Exists(dest)) throw new InvalidDataException("Invalid update payload: " + name);
                string next = Hash(path);
                string previous = File.Exists(dest) ? Hash(dest) : "-";
                if (next != previous) plan.Add(new Change { Name = name, Next = next, Previous = previous });
            }
        }

        private static void WritePlan(string staging, List<Change> plan)
        {
            string draft = CheckedChild(staging, "transaction.tmp");
            using (FileStream file = new FileStream(draft, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (StreamWriter writer = new StreamWriter(file, new UTF8Encoding(false)))
            {
                writer.WriteLine(Header);
                foreach (Change c in plan) writer.WriteLine(c.Previous + "\t" + c.Next + "\t" + c.Name);
                writer.Flush();
                file.Flush(true);
            }
            // Only a complete and flushed intent journal may precede any replacement.
            File.Move(draft, CheckedChild(staging, Pending));
        }

        private static List<Change> ReadPlan(string path)
        {
            if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("Oversized update journal.");
            using (StreamReader reader = File.OpenText(path))
            {
                if (reader.ReadLine() != Header) throw new InvalidDataException("Invalid update journal.");
                List<Change> changes = new List<Change>();
                HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (string line = reader.ReadLine() ?? ""; line.Length != 0; line = reader.ReadLine() ?? "")
                {
                    string[] fields = line.Split('\t');
                    if (fields.Length != 3 || (fields[0] != "-" && !ValidHash(fields[0])) || !ValidHash(fields[1]) ||
                        !names.Add(fields[2]) || names.Count > MaxFiles || fields[2].StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Invalid update journal entry.");
                    ValidateName(fields[2]);
                    changes.Add(new Change { Previous = fields[0], Next = fields[1], Name = fields[2] });
                }
                if (!reader.EndOfStream) throw new InvalidDataException("Unexpected blank update journal entry.");
                return changes;
            }
        }

        private static bool ValidHash(string value)
        {
            return value.Length == 64 && Array.TrueForAll(value.ToCharArray(), Uri.IsHexDigit);
        }

        private static bool SameHash(string file, string expected)
        {
            return File.Exists(file) && String.Equals(expected, Hash(file), StringComparison.OrdinalIgnoreCase);
        }

        private static string Hash(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream file = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
        }

        private static string CheckedChild(string directory, string name)
        {
            ValidateName(name);
            string path = Path.Combine(directory, name);
            CheckPath(path);
            return path;
        }

        private static void ValidateName(string name)
        {
            foreach (string part in name.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                if (part.Length == 0 || part == "." || part == ".." || part.EndsWith(".", StringComparison.Ordinal) ||
                    part.EndsWith(" ", StringComparison.Ordinal) || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidDataException("Invalid update path.");
                string stem = part.Split('.')[0].ToUpperInvariant();
                if (stem == "CON" || stem == "NUL" || stem == "PRN" || stem == "AUX" || stem == "CONIN$" || stem == "CONOUT$" ||
                    (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                     "0123456789¹²³".IndexOf(stem[3]) >= 0))
                    throw new InvalidDataException("Device path in update.");
            }
        }

        private static string FullDirectory(string value)
        {
            string path = Path.GetFullPath(value);
            if (Path.GetPathRoot(path) != path) path = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            CheckPath(path);
            return path;
        }

        private static bool IsStageName(string value)
        {
            Guid ignored;
            return value.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParseExact(value.Substring(Prefix.Length), "N", out ignored);
        }

        private static string ValidateStage(string target, string staging)
        {
            staging = FullDirectory(staging);
            if (!String.Equals(Parent(staging), target, StringComparison.OrdinalIgnoreCase) || !IsStageName(Path.GetFileName(staging)))
                throw new InvalidDataException("Staging is not an update directory in this installation.");
            return staging;
        }

        private static string Parent(string path) { return Path.GetDirectoryName(path) ?? ""; }

        private static void CheckPath(string path)
        {
            // Check ancestors before descendants; Directory.Exists silently ignores
            // certain access failures and is insufficient for rejecting broken links.
            string parent = Parent(path);
            if (parent.Length != 0) CheckPath(parent);
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("A link is not permitted in update paths: " + path);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        private static void RetrySharingViolation(Action operation)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { operation(); return; }
                catch (IOException error)
                {
                    int code = error.HResult & 65535;
                    if (attempt >= 12 || (code != 32 && code != 33)) throw;
                    Thread.Sleep(150);
                }
            }
        }
    }
}