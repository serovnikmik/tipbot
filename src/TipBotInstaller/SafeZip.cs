using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace TipBotInstaller
{
    internal static class SafeZip
    {
        internal static string HashFile(string path)
        {
            using (FileStream input = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }

        internal static void Extract(string archivePath, string destination, int maximumEntries, long maximumTotalBytes)
        {
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new InstallerException("ZIP extraction destination already exists.");
            Directory.CreateDirectory(destination);
            using (ZipArchive archive = ZipFile.OpenRead(archivePath))
            {
                if (archive.Entries.Count == 0 || archive.Entries.Count > maximumEntries)
                    throw new InstallerException("ZIP entry count is outside the allowed limits.");
                long total = 0;
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string name = entry.FullName;
                    if (name.Length == 0 || name.Length > 512 || name.EndsWith("/", StringComparison.Ordinal)
                        || name.IndexOf('\0') >= 0 || Path.IsPathRooted(name) || name.IndexOf(':') >= 0)
                        throw new InstallerException("ZIP contains an unsafe entry path.");
                    name = name.Replace('\\', '/');
                    string[] parts = name.Split('/');
                    foreach (string part in parts)
                        if (part.Length == 0 || part == "." || part == ".." || part.EndsWith(" ", StringComparison.Ordinal)
                            || part.EndsWith(".", StringComparison.Ordinal))
                            throw new InstallerException("ZIP contains an unsafe entry segment.");
                    if (!names.Add(name)) throw new InstallerException("ZIP contains duplicate entry paths.");
                    int unixType = (entry.ExternalAttributes >> 16) & 0xF000;
                    if (unixType == 0xA000 || unixType == 0x2000 || unixType == 0x6000 || unixType == 0x1000)
                        throw new InstallerException("ZIP contains a link or special filesystem entry.");
                    if (entry.Length < 0 || entry.Length > 128 * 1024 * 1024 || total > maximumTotalBytes - entry.Length)
                        throw new InstallerException("ZIP expands beyond the allowed limits.");
                    total += entry.Length;
                    string output = Path.GetFullPath(Path.Combine(destination, name.Replace('/', Path.DirectorySeparatorChar)));
                    string prefix = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    if (!output.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        throw new InstallerException("ZIP entry escapes the extraction root.");
                    Directory.CreateDirectory(Path.GetDirectoryName(output));
                    using (Stream input = entry.Open())
                    using (var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        byte[] buffer = new byte[81920];
                        long written = 0;
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            written += read;
                            if (written > entry.Length) throw new InstallerException("ZIP entry expands beyond its declared size.");
                            file.Write(buffer, 0, read);
                        }
                        if (written != entry.Length) throw new InstallerException("ZIP entry is truncated.");
                        file.Flush(true);
                    }
                }
            }
        }

        internal static byte[] ReadEntry(string archivePath, string expectedName, int maximumBytes)
        {
            using (ZipArchive archive = ZipFile.OpenRead(archivePath))
            {
                ZipArchiveEntry found = null;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (!string.Equals(entry.FullName.Replace('\\', '/'), expectedName, StringComparison.Ordinal)) continue;
                    if (found != null) throw new InstallerException("ZIP contains a duplicate manifest.");
                    found = entry;
                }
                if (found == null || found.Length > maximumBytes) throw new InstallerException("ZIP manifest is missing or too large.");
                using (Stream input = found.Open())
                using (var output = new MemoryStream())
                {
                    byte[] buffer = new byte[8192];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (output.Length > maximumBytes - read) throw new InstallerException("ZIP manifest exceeds its limit.");
                        output.Write(buffer, 0, read);
                    }
                    return output.ToArray();
                }
            }
        }

        internal static string Ascii(byte[] bytes)
        {
            foreach (byte value in bytes) if (value > 0x7f) throw new InstallerException("Manifest must be ASCII.");
            return Encoding.ASCII.GetString(bytes);
        }
    }
}
