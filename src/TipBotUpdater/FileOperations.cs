using System;
using System.IO;
using System.Security.Cryptography;

namespace TipBotUpdater
{
    internal static class FileOperations
    {
        internal static void PreserveAvatar(InstallPaths paths, string workRoot)
        {
            string destination = PreservedAvatarPath(workRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            FileInfo source = new FileInfo(paths.LiveAvatar);
            if (!source.Exists || source.Length == 0 || source.Length > 16 * 1024 * 1024)
                throw new UpdateException("Current custom avatar is missing, empty, or too large.");
            File.Copy(source.FullName, destination, false);
            if (!string.Equals(Hash(source.FullName), Hash(destination), StringComparison.Ordinal))
                throw new UpdateException("Preserved custom avatar checksum mismatch.");
        }

        internal static void RestoreAvatar(InstallPaths paths, string workRoot)
        {
            string source = PreservedAvatarPath(workRoot);
            if (!File.Exists(source)) throw new UpdateException("Preserved custom avatar is missing.");
            string destination = paths.LiveAvatar;
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            string temporary = destination + ".updater-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.Copy(source, temporary, false);
                if (!string.Equals(Hash(source), Hash(temporary), StringComparison.Ordinal))
                    throw new UpdateException("Restored custom avatar checksum mismatch.");
                if (File.Exists(destination)) File.Replace(temporary, destination, null);
                else File.Move(temporary, destination);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            if (!string.Equals(Hash(source), Hash(destination), StringComparison.Ordinal))
                throw new UpdateException("Live custom avatar checksum mismatch after restore.");
        }

        internal static string PreservedAvatarPath(string workRoot)
        {
            return Path.Combine(workRoot, "preserved", InstallPaths.AvatarRelativePath);
        }

        internal static void CopyDirectory(string source, string destination)
        {
            DirectoryInfo sourceInfo = new DirectoryInfo(source);
            if (!sourceInfo.Exists || (sourceInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new UpdateException("Backup directory is missing or is a reparse point.");
            Directory.CreateDirectory(destination);
            foreach (FileInfo file in sourceInfo.GetFiles())
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0) throw new UpdateException("Backup contains a reparse point.");
                file.CopyTo(Path.Combine(destination, file.Name), false);
            }
            foreach (DirectoryInfo directory in sourceInfo.GetDirectories())
                CopyDirectory(directory.FullName, Path.Combine(destination, directory.Name));
        }

        private static string Hash(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }
    }
}
