using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace TipBotUpdater.Tests
{
    internal static class PackageTests
    {
        internal static void Valid()
        {
            using (DisposableDirectory temp = new DisposableDirectory())
            {
                var files = PackageTestData.ValidFiles("1.2.3");
                string zip = PackageTestData.WriteZip(temp.Path, files);
                string root = PackageTestData.Extract(zip, temp.Path, "1.2.3");
                Assert.True(File.Exists(Path.Combine(root, "tools", "update_tipbot.ps1")), "Validated package was not extracted.");
                Assert.Equal(files.Count.ToString(), Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length.ToString());
            }
        }

        internal static void WrongVersion()
        {
            Reject(PackageTestData.ValidFiles("1.2.4"), "1.2.3");
        }

        internal static void ManifestTamper()
        {
            var files = PackageTestData.ValidFiles("1.2.3");
            files["README.md"] = Encoding.ASCII.GetBytes("tampered");
            Reject(files, "1.2.3");
        }

        internal static void ManifestExtraEntry()
        {
            var files = PackageTestData.ValidFiles("1.2.3");
            string manifest = Encoding.ASCII.GetString(files["MANIFEST.sha256"]);
            files["MANIFEST.sha256"] = Encoding.ASCII.GetBytes(new string('0', 64) + "  aaa.txt\n" + manifest);
            Reject(files, "1.2.3");
        }

        internal static void BadSbSidecar()
        {
            var files = PackageTestData.ValidFiles("1.2.3");
            files["streamerbot/tipbot.sb.sha256"] = Encoding.ASCII.GetBytes(new string('0', 64) + "  tipbot.sb\n");
            PackageTestData.RebuildManifest(files);
            Reject(files, "1.2.3");
        }

        internal static void UnsafePaths()
        {
            string[] relativeNames = { "../evil", "bad\\evil", "file:stream", "folder//file", "./file", "CON", "name.", "name " };
            foreach (string name in relativeNames)
            {
                using (DisposableDirectory temp = new DisposableDirectory())
                {
                    string zip = PackageTestData.WriteRawZip(temp.Path, new[] { "TipBot/" + name });
                    Assert.Throws(() => PackageTestData.Extract(zip, temp.Path, "1.2.3"));
                }
            }
            string[] rootedNames = { "/TipBot/evil", "Other/file", "C:/TipBot/evil", "TipBot/", "TipBot" };
            foreach (string name in rootedNames)
            {
                using (DisposableDirectory temp = new DisposableDirectory())
                {
                    string zip = PackageTestData.WriteRawZip(temp.Path, new[] { name });
                    Assert.Throws(() => PackageTestData.Extract(zip, temp.Path, "1.2.3"));
                }
            }
        }

        internal static void Duplicates()
        {
            using (DisposableDirectory temp = new DisposableDirectory())
            {
                string path = Path.Combine(temp.Path, "duplicate.zip");
                using (ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    CreateEntry(zip, "TipBot/README.md");
                    CreateEntry(zip, "TipBot/README.md");
                }
                Assert.Throws(() => PackageTestData.Extract(path, temp.Path, "1.2.3"));
            }
            using (DisposableDirectory temp = new DisposableDirectory())
            {
                string path = Path.Combine(temp.Path, "collision.zip");
                using (ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    CreateEntry(zip, "TipBot/README.md");
                    CreateEntry(zip, "TipBot/readme.md");
                }
                Assert.Throws(() => PackageTestData.Extract(path, temp.Path, "1.2.3"));
            }
        }

        internal static void ForbiddenData()
        {
            string[] names = { "data/tipbot.db", "backups/old.zip", "logs/update.txt", "config/auth.db",
                "config/api-token.json", "config/global.json", "data/tipbot.db-wal", "config/private.pfx" };
            foreach (string name in names)
            {
                using (DisposableDirectory temp = new DisposableDirectory())
                {
                    string zip = PackageTestData.WriteRawZip(temp.Path, new[] { "TipBot/" + name });
                    Assert.Throws(() => PackageTestData.Extract(zip, temp.Path, "1.2.3"));
                }
            }
        }

        internal static void MissingRequiredPayload()
        {
            foreach (string name in PackageTestData.RequiredPayload)
            {
                var files = PackageTestData.ValidFiles("1.2.3");
                files.Remove(name);
                PackageTestData.RebuildManifest(files);
                Reject(files, "1.2.3");
            }
        }

        private static void Reject(Dictionary<string, byte[]> files, string expectedVersion)
        {
            using (DisposableDirectory temp = new DisposableDirectory())
            {
                string zip = PackageTestData.WriteZip(temp.Path, files);
                Assert.Throws(() => PackageTestData.Extract(zip, temp.Path, expectedVersion));
            }
        }

        private static void CreateEntry(ZipArchive zip, string name)
        {
            ZipArchiveEntry entry = zip.CreateEntry(name);
            using (Stream output = entry.Open()) output.WriteByte(1);
        }
    }
}
