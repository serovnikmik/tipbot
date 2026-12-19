using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace TipBotUpdater
{
    public static class PackageVerifier
    {
        private const int MaximumEntries = 256;
        private const long MaximumEntryBytes = 64L * 1024 * 1024;
        private const long MaximumTotalBytes = 128L * 1024 * 1024;
        private const int MaximumManifestBytes = 1024 * 1024;
        private static readonly HashSet<string> ForbiddenParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "data", "backup", "backups", "log", "logs", ".git", ".nuget", "packages", "obj", "tests", "test"
        };
        private static readonly HashSet<string> ForbiddenExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".db", ".sqlite", ".sqlite3", ".log", ".bak", ".tmp", ".env", ".key", ".pem", ".pfx", ".p12"
        };
        private static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };
        private static readonly string[] RequiredPayload =
        {
            "bin/TipBot.dll",
            "bin/System.Data.SQLite.dll",
            "bin/e_sqlite3.dll",
            "bin/System.Net.WebSockets.Client.dll",
            "bin/System.Net.WebSockets.dll",
            "bin/System.Runtime.Serialization.dll",
            "bin/System.Runtime.Serialization.Formatters.dll",
            "bin/System.Runtime.Serialization.Json.dll",
            "bin/System.Runtime.Serialization.Primitives.dll",
            "bin/System.Runtime.Serialization.Xml.dll",
            "config/settings.json",
            "config/extension.local.example.json",
            "marker/index.html",
            "assets/tip-button-inactive-112x50.png",
            "assets/twitch-moderator-badge.png"
        };

        public static string ValidateAndExtract(string zipPath, string expectedVersion, string extractionRoot)
        {
            StableVersion expected = StableVersion.Parse(expectedVersion);
            string fullExtractionRoot = Path.GetFullPath(extractionRoot);
            if (Directory.Exists(fullExtractionRoot) || File.Exists(fullExtractionRoot))
                throw new UpdateException("Package extraction destination already exists.");
            List<ZipArchiveEntry> entries = new List<ZipArchiveEntry>();
            HashSet<string> uniqueNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            using (ZipArchive archive = ZipFile.OpenRead(zipPath))
            {
                if (archive.Entries.Count == 0 || archive.Entries.Count > MaximumEntries)
                    throw new UpdateException("Package ZIP entry count is outside the allowed limits.");
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    ValidateEntry(entry, uniqueNames);
                    if (entry.Length > MaximumEntryBytes || total > MaximumTotalBytes - entry.Length)
                        throw new UpdateException("Package uncompressed size exceeds the allowed limits.");
                    total += entry.Length;
                    entries.Add(entry);
                }
                Directory.CreateDirectory(fullExtractionRoot);
                try
                {
                    foreach (ZipArchiveEntry entry in entries) ExtractEntry(entry, fullExtractionRoot);
                }
                catch (UpdateException) { throw; }
                catch (Exception ex) { throw new UpdateException("Package ZIP entry cannot be safely decoded.", ex); }
            }
            string packageRoot = Path.Combine(fullExtractionRoot, "TipBot");
            VerifyExtractedPackage(packageRoot, expected);
            return packageRoot;
        }

        private static void ValidateEntry(ZipArchiveEntry entry, HashSet<string> uniqueNames)
        {
            string name = entry.FullName;
            if (name.Length == 0 || name.Length > 512 || name.EndsWith("/", StringComparison.Ordinal) ||
                name.IndexOf('\\') >= 0 || name.IndexOf(':') >= 0 || Path.IsPathRooted(name))
                throw new UpdateException("Package ZIP contains an unsafe path, directory, backslash, or ADS.");
            foreach (char c in name) if (char.IsControl(c)) throw new UpdateException("Package ZIP path contains control characters.");
            string[] parts = name.Split('/');
            if (parts.Length < 2 || parts[0] != "TipBot") throw new UpdateException("Package ZIP must have one exact TipBot root.");
            for (int i = 1; i < parts.Length; i++) ValidatePart(parts[i]);
            string relative = string.Join("/", parts, 1, parts.Length - 1);
            ValidateForbiddenName(relative);
            string collisionKey = name.Normalize(NormalizationForm.FormC);
            if (!uniqueNames.Add(collisionKey)) throw new UpdateException("Package ZIP contains duplicate or colliding paths.");
            int unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixType == 0xA000 || unixType == 0x2000 || unixType == 0x6000 || unixType == 0x1000)
                throw new UpdateException("Package ZIP contains a link or special filesystem entry.");
        }

        private static void ValidatePart(string part)
        {
            if (part.Length == 0 || part == "." || part == ".." || part.EndsWith(" ", StringComparison.Ordinal) ||
                part.EndsWith(".", StringComparison.Ordinal)) throw new UpdateException("Package ZIP contains an unsafe path segment.");
            string baseName = part.Split('.')[0];
            if (ReservedNames.Contains(baseName)) throw new UpdateException("Package ZIP contains a reserved Windows filename.");
        }

        private static void ValidateForbiddenName(string relative)
        {
            string[] parts = relative.Split('/');
            foreach (string rawPart in parts)
            {
                string part = rawPart.ToLowerInvariant();
                if (ForbiddenParts.Contains(part) || part == "auth.db" || part.Contains("token") ||
                    part.Contains("secret") || part.Contains("credential") ||
                    (part.StartsWith("global", StringComparison.Ordinal) && part.EndsWith(".json", StringComparison.Ordinal)))
                    throw new UpdateException("Package contains a forbidden secret, database, backup, log, or runtime path.");
                if (ForbiddenExtensions.Contains(Path.GetExtension(part)) || part.EndsWith(".db-wal", StringComparison.Ordinal) ||
                    part.EndsWith(".db-shm", StringComparison.Ordinal) || part.EndsWith(".db-journal", StringComparison.Ordinal))
                    throw new UpdateException("Package contains a forbidden database, backup, log, or secret file.");
            }
        }

        private static void ExtractEntry(ZipArchiveEntry entry, string extractionRoot)
        {
            string destination = Path.GetFullPath(Path.Combine(extractionRoot, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            string prefix = extractionRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!destination.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("Package ZIP entry escapes the extraction root.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            using (Stream input = entry.Open())
            using (FileStream output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > entry.Length || total > MaximumEntryBytes)
                        throw new UpdateException("Package ZIP entry expands beyond its declared size.");
                    output.Write(buffer, 0, read);
                }
                if (total != entry.Length) throw new UpdateException("Package ZIP entry is truncated.");
                output.Flush(true);
            }
        }

        private static void VerifyExtractedPackage(string packageRoot, StableVersion expected)
        {
            if (!Directory.Exists(packageRoot)) throw new UpdateException("Package TipBot root is missing.");
            Dictionary<string, string> files = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string path in Directory.GetFiles(packageRoot, "*", SearchOption.AllDirectories))
            {
                FileInfo info = new FileInfo(path);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new UpdateException("Package contains a reparse point.");
                string relative = path.Substring(packageRoot.Length + 1).Replace(Path.DirectorySeparatorChar, '/');
                files.Add(relative, path);
            }
            foreach (string required in RequiredPayload)
                if (!files.ContainsKey(required))
                    throw new UpdateException("Package required payload is missing: " + required);
            string manifestPath;
            if (!files.TryGetValue("MANIFEST.sha256", out manifestPath))
                throw new UpdateException("Package MANIFEST.sha256 is missing.");
            if (new FileInfo(manifestPath).Length > MaximumManifestBytes) throw new UpdateException("Package manifest is too large.");
            string manifest = ReadStrictAscii(manifestPath);
            Dictionary<string, string> declared = ParseManifest(manifest);
            string[] actualPayload = files.Keys.Where(name => name != "MANIFEST.sha256").OrderBy(name => name, StringComparer.Ordinal).ToArray();
            if (declared.Count != actualPayload.Length || actualPayload.Any(name => !declared.ContainsKey(name)))
                throw new UpdateException("Package manifest file list does not exactly match the ZIP payload.");
            foreach (KeyValuePair<string, string> item in declared)
            {
                string path;
                if (!files.TryGetValue(item.Key, out path) || !string.Equals(item.Value, HashFile(path), StringComparison.Ordinal))
                    throw new UpdateException("Package manifest digest mismatch.");
            }
            StringBuilder deterministic = new StringBuilder();
            foreach (string name in actualPayload) deterministic.Append(declared[name]).Append("  ").Append(name).Append('\n');
            if (!string.Equals(manifest, deterministic.ToString(), StringComparison.Ordinal))
                throw new UpdateException("Package manifest is not exact deterministic ASCII.");
            VerifySbSidecar(files, "streamerbot/install.patched.sb");
            VerifySbSidecar(files, "streamerbot/tipbot.sb");
            string updateScript;
            if (!files.TryGetValue("tools/update_tipbot.ps1", out updateScript))
                throw new UpdateException("Package update script is missing.");
            string sbPath;
            if (!files.TryGetValue("streamerbot/tipbot.sb", out sbPath))
                throw new UpdateException("Package tipbot.sb is missing.");
            string packageVersion = ReadSbVersion(sbPath);
            if (!string.Equals(packageVersion, expected.Canonical, StringComparison.Ordinal))
                throw new UpdateException("Package tipbot.sb version does not match the expected version.");
        }

        private static Dictionary<string, string> ParseManifest(string manifest)
        {
            if (manifest.Length == 0 || manifest[manifest.Length - 1] != '\n' || manifest.IndexOf('\r') >= 0)
                throw new UpdateException("Package manifest must use exact LF line endings.");
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
            string[] lines = manifest.Substring(0, manifest.Length - 1).Split('\n');
            string previous = null;
            foreach (string line in lines)
            {
                if (line.Length < 68 || line[64] != ' ' || line[65] != ' ') throw new UpdateException("Package manifest line is malformed.");
                string digest = line.Substring(0, 64).ToLowerInvariant();
                foreach (char c in digest) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                    throw new UpdateException("Package manifest digest is malformed.");
                string name = line.Substring(66);
                if (name.Length == 0 || name.IndexOf('\\') >= 0 || name.IndexOf(':') >= 0 || name.StartsWith("/", StringComparison.Ordinal))
                    throw new UpdateException("Package manifest contains an unsafe filename.");
                string[] parts = name.Split('/');
                foreach (string part in parts) ValidatePart(part);
                ValidateForbiddenName(name);
                if (result.ContainsKey(name) || (previous != null && StringComparer.Ordinal.Compare(previous, name) >= 0))
                    throw new UpdateException("Package manifest contains duplicate or unsorted filenames.");
                result.Add(name, digest);
                previous = name;
            }
            return result;
        }

        private static void VerifySbSidecar(Dictionary<string, string> files, string name)
        {
            string artifact;
            string sidecar;
            if (!files.TryGetValue(name, out artifact) || !files.TryGetValue(name + ".sha256", out sidecar))
                throw new UpdateException("Package Streamer.bot artifact or checksum sidecar is missing.");
            if (new FileInfo(sidecar).Length > 4096) throw new UpdateException("Package Streamer.bot sidecar is too large.");
            string digest = ChecksumSidecar.Parse(ReadStrictAscii(sidecar), Path.GetFileName(name));
            if (!string.Equals(digest, HashFile(artifact), StringComparison.Ordinal))
                throw new UpdateException("Package Streamer.bot checksum sidecar mismatch.");
        }

        private static string ReadStrictAscii(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            foreach (byte value in bytes) if (value > 0x7f) throw new UpdateException("Package checksum file must be ASCII.");
            return Encoding.ASCII.GetString(bytes);
        }

        private static string HashFile(string path)
        {
            using (FileStream input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }

        internal static string ReadSbVersion(string path)
        {
            const int maximumPackedBytes = 16 * 1024 * 1024;
            const int maximumJsonBytes = 32 * 1024 * 1024;
            try
            {
                string encoded = File.ReadAllText(path, Encoding.ASCII);
                byte[] packed = Convert.FromBase64String(encoded);
                if (packed.Length > maximumPackedBytes || packed.Length < 5 ||
                    packed[0] != (byte)'S' || packed[1] != (byte)'B' || packed[2] != (byte)'A' || packed[3] != (byte)'E' ||
                    !string.Equals(encoded, Convert.ToBase64String(packed), StringComparison.Ordinal))
                    throw new UpdateException("Package tipbot.sb has an invalid SBAE envelope.");
                using (MemoryStream compressed = new MemoryStream(packed, 4, packed.Length - 4, false))
                using (GZipStream gzip = new GZipStream(compressed, CompressionMode.Decompress))
                using (MemoryStream json = new MemoryStream())
                {
                    byte[] buffer = new byte[81920];
                    int read;
                    while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (json.Length > maximumJsonBytes - read) throw new UpdateException("Package tipbot.sb JSON is too large.");
                        json.Write(buffer, 0, read);
                    }
                    string text = Encoding.UTF8.GetString(json.ToArray()).TrimStart('\uFEFF');
                    Dictionary<string, object> document = JsonUtility.ReadObject(text, "tipbot.sb");
                    object metaValue;
                    Dictionary<string, object> meta = document.TryGetValue("meta", out metaValue) ? metaValue as Dictionary<string, object> : null;
                    if (meta == null) throw new UpdateException("Package tipbot.sb metadata is missing.");
                    return JsonUtility.GetRequiredString(meta, "version", "tipbot.sb metadata");
                }
            }
            catch (UpdateException) { throw; }
            catch (Exception ex) { throw new UpdateException("Package tipbot.sb cannot be decoded safely.", ex); }
        }
    }
}
