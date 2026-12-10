using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace TipBotUpdater
{
    internal static class BackupRetention
    {
        internal const string SuccessMarkerName = ".tipbot-updater-success";
        private const string SuccessMarkerContent = "TipBotUpdater automatic backup succeeded\n";

        internal static void MarkSuccessful(InstallPaths paths, string backupDirectory, string expectedVersion)
        {
            string path = ValidateDirectBackupDirectory(paths, backupDirectory);
            if (!Directory.Exists(Path.Combine(path, "data")) || !Directory.Exists(Path.Combine(path, "TipBot")))
                throw new UpdateException("Completed automatic backup does not contain both data and TipBot.");
            if (IsReparsePoint(path)) throw new UpdateException("Successful automatic backup is a reparse point.");
            string marker = Path.Combine(path, SuccessMarkerName);
            File.WriteAllText(marker, SuccessMarkerContent + expectedVersion + "\n", new UTF8Encoding(false));
        }

        internal static int PruneSuccessful(InstallPaths paths, int maximumToKeep)
        {
            if (maximumToKeep < 1) throw new ArgumentOutOfRangeException("maximumToKeep");
            if (!Directory.Exists(paths.AutoBackupsRoot)) return 0;
            if (IsReparsePoint(paths.AutoBackupsRoot) || IsReparsePoint(Path.GetDirectoryName(paths.AutoBackupsRoot)))
                throw new UpdateException("Automatic backup retention refuses a reparse-point root.");
            List<Candidate> successful = new List<Candidate>();
            foreach (DirectoryInfo directory in new DirectoryInfo(paths.AutoBackupsRoot).EnumerateDirectories())
            {
                DateTime timestamp;
                Guid id;
                if (!TryParseName(directory.Name, out timestamp, out id) || IsReparsePoint(directory.FullName)) continue;
                if (!IsSuccessful(directory.FullName) || ContainsReparsePoint(directory.FullName)) continue;
                successful.Add(new Candidate { Path = directory.FullName, Timestamp = timestamp, Name = directory.Name });
            }
            int deleted = 0;
            foreach (Candidate candidate in successful.OrderByDescending(item => item.Timestamp)
                         .ThenByDescending(item => item.Name, StringComparer.Ordinal).Skip(maximumToKeep))
            {
                string fullPath = Path.GetFullPath(candidate.Path);
                if (!string.Equals(Path.GetDirectoryName(fullPath), paths.AutoBackupsRoot, StringComparison.OrdinalIgnoreCase) ||
                    !IsRecognizedDirectoryName(Path.GetFileName(fullPath)) || !IsSuccessful(fullPath) ||
                    IsReparsePoint(fullPath) || ContainsReparsePoint(fullPath)) continue;
                Directory.Delete(fullPath, true);
                deleted++;
            }
            return deleted;
        }

        internal static bool IsRecognizedDirectoryName(string name)
        {
            DateTime timestamp;
            Guid id;
            return TryParseName(name, out timestamp, out id);
        }

        private static bool IsSuccessful(string path)
        {
            string marker = Path.Combine(path, SuccessMarkerName);
            if (!Directory.Exists(Path.Combine(path, "data")) || !Directory.Exists(Path.Combine(path, "TipBot")) ||
                !File.Exists(marker) || IsReparsePoint(marker)) return false;
            try
            {
                string text = File.ReadAllText(marker, Encoding.UTF8);
                if (!text.StartsWith(SuccessMarkerContent, StringComparison.Ordinal) || text.Length > 160) return false;
                StableVersion ignored;
                return StableVersion.TryParse(text.Substring(SuccessMarkerContent.Length).TrimEnd('\r', '\n'), out ignored);
            }
            catch { return false; }
        }

        private static bool ContainsReparsePoint(string root)
        {
            try
            {
                Stack<DirectoryInfo> pending = new Stack<DirectoryInfo>();
                pending.Push(new DirectoryInfo(root));
                while (pending.Count != 0)
                {
                    foreach (FileSystemInfo item in pending.Pop().EnumerateFileSystemInfos())
                    {
                        if ((item.Attributes & FileAttributes.ReparsePoint) != 0) return true;
                        DirectoryInfo directory = item as DirectoryInfo;
                        if (directory != null) pending.Push(directory);
                    }
                }
                return false;
            }
            catch { return true; }
        }

        private static string ValidateDirectBackupDirectory(InstallPaths paths, string backupDirectory)
        {
            string full = Path.GetFullPath(backupDirectory).TrimEnd(Path.DirectorySeparatorChar);
            if (!string.Equals(Path.GetDirectoryName(full), paths.AutoBackupsRoot, StringComparison.OrdinalIgnoreCase) ||
                !IsRecognizedDirectoryName(Path.GetFileName(full)) || !Directory.Exists(full))
                throw new UpdateException("Automatic backup directory is invalid.");
            return full;
        }

        private static bool TryParseName(string name, out DateTime timestamp, out Guid id)
        {
            timestamp = DateTime.MinValue;
            id = Guid.Empty;
            if (name == null || name.Length != 56 || name[23] != '-') return false;
            if (!Guid.TryParseExact(name.Substring(24), "N", out id)) return false;
            return DateTime.TryParseExact(name.Substring(0, 23), "yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out timestamp);
        }

        private static bool IsReparsePoint(string path)
        {
            if (string.IsNullOrEmpty(path) || (!Directory.Exists(path) && !File.Exists(path))) return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }

        private sealed class Candidate
        {
            internal string Path;
            internal string Name;
            internal DateTime Timestamp;
        }
    }
}
