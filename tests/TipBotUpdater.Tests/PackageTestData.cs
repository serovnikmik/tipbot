using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace TipBotUpdater.Tests
{
    internal static class PackageTestData
    {
        internal static readonly string[] RequiredPayload =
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

        internal static Dictionary<string, byte[]> ValidFiles(string version)
        {
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                { "README.md", Encoding.UTF8.GetBytes("test package\n") },
                { "assets/rakiyana_avatar_icon.png", new byte[] { 1, 2, 3, 4 } },
                { "tools/update_tipbot.ps1", Encoding.ASCII.GetBytes("param([switch]$NoStart)\n") },
                { "streamerbot/install.patched.sb", Encoding.ASCII.GetBytes("install-test") },
                { "streamerbot/tipbot.sb", MakeSb(version) }
            };
            foreach (string name in RequiredPayload)
                files.Add(name, Encoding.ASCII.GetBytes("required test payload: " + name + "\n"));
            AddSidecar(files, "streamerbot/install.patched.sb");
            AddSidecar(files, "streamerbot/tipbot.sb");
            string manifest = string.Join("", files.Keys.OrderBy(name => name, StringComparer.Ordinal)
                .Select(name => Hash(files[name]) + "  " + name + "\n"));
            files.Add("MANIFEST.sha256", Encoding.ASCII.GetBytes(manifest));
            return files;
        }

        internal static string WriteZip(string directory, Dictionary<string, byte[]> files)
        {
            string path = Path.Combine(directory, "package.zip");
            using (ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create))
                foreach (KeyValuePair<string, byte[]> file in files)
                {
                    ZipArchiveEntry entry = zip.CreateEntry("TipBot/" + file.Key, CompressionLevel.Optimal);
                    using (Stream output = entry.Open()) output.Write(file.Value, 0, file.Value.Length);
                }
            return path;
        }

        internal static void RebuildManifest(Dictionary<string, byte[]> files)
        {
            files.Remove("MANIFEST.sha256");
            string manifest = string.Join("", files.Keys.OrderBy(name => name, StringComparer.Ordinal)
                .Select(name => Hash(files[name]) + "  " + name + "\n"));
            files.Add("MANIFEST.sha256", Encoding.ASCII.GetBytes(manifest));
        }

        internal static string WriteRawZip(string directory, IEnumerable<string> names)
        {
            string path = Path.Combine(directory, "raw.zip");
            using (ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create))
                foreach (string name in names)
                {
                    ZipArchiveEntry entry = zip.CreateEntry(name);
                    using (Stream output = entry.Open()) output.WriteByte(1);
                }
            return path;
        }

        internal static string Extract(string zip, string directory, string version)
        {
            return PackageVerifier.ValidateAndExtract(zip, version, Path.Combine(directory, "extracted"));
        }

        internal static string Hash(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        private static void AddSidecar(Dictionary<string, byte[]> files, string name)
        {
            string sidecar = Hash(files[name]) + "  " + Path.GetFileName(name) + "\n";
            files.Add(name + ".sha256", Encoding.ASCII.GetBytes(sidecar));
        }

        private static byte[] MakeSb(string version)
        {
            byte[] json = Encoding.UTF8.GetBytes("{\"meta\":{\"version\":\"" + version + "\"},\"data\":{}}");
            using (MemoryStream packed = new MemoryStream())
            {
                packed.Write(Encoding.ASCII.GetBytes("SBAE"), 0, 4);
                using (GZipStream gzip = new GZipStream(packed, CompressionMode.Compress, true)) gzip.Write(json, 0, json.Length);
                return Encoding.ASCII.GetBytes(Convert.ToBase64String(packed.ToArray()));
            }
        }
    }
}
