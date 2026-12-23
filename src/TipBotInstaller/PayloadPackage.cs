using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace TipBotInstaller
{
    internal sealed class PayloadPackage : IDisposable
    {
        private static readonly string[] RuntimeFiles =
        {
            "overlay/index.html", "admin/index.html", "marker/index.html", "assets/tip-frame.png",
            "assets/tip-frame-empty.png", "assets/tip-button-inactive-112x50.png", "assets/rakiyana_avatar_icon.png",
            "assets/twitch-profile-icon.png", "assets/twitch-moderator-badge.png", "assets/fonts/radiance-light.otf",
            "assets/Ui_coins.mp3", "config/extension.local.example.json"
        };
        private static readonly string[] BinaryFiles =
        {
            "TipBot.dll", "System.Data.SQLite.dll", "e_sqlite3.dll", "System.Net.WebSockets.Client.dll",
            "System.Net.WebSockets.dll", "System.Runtime.Serialization.dll", "System.Runtime.Serialization.Formatters.dll",
            "System.Runtime.Serialization.Json.dll", "System.Runtime.Serialization.Primitives.dll",
            "System.Runtime.Serialization.Xml.dll"
        };

        private PayloadPackage(string workRoot, string packageRoot)
        {
            WorkRoot = workRoot;
            PackageRoot = packageRoot;
        }

        internal string WorkRoot { get; private set; }
        internal string PackageRoot { get; private set; }

        internal static PayloadPackage Open()
        {
            string work = Path.Combine(Path.GetTempPath(), "TipStreamersSetup", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            string archive = Path.Combine(work, "payload.zip");
            string sidecar = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TipStreamersSetup.payload.zip");
            using (Stream embedded = Assembly.GetExecutingAssembly().GetManifestResourceStream("TipStreamersSetup.payload.zip"))
            {
                if (embedded != null)
                {
                    using (var output = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None)) embedded.CopyTo(output);
                }
                else if (File.Exists(sidecar)) File.Copy(sidecar, archive, false);
                else throw new InstallerException("TipBot payload is missing from the installer.");
            }
            VerifyManifest(archive);
            string extraction = Path.Combine(work, "package");
            SafeZip.Extract(archive, extraction, 256, 128L * 1024 * 1024);
            string root = Path.Combine(extraction, "TipBot");
            if (!Directory.Exists(root)) throw new InstallerException("TipBot payload root is missing.");
            return new PayloadPackage(work, root);
        }

        internal void Deploy(InstallPaths paths, string channelName)
        {
            if (Directory.Exists(paths.TipBotRoot) || Directory.Exists(paths.UpdaterRoot))
                throw new InstallerException("TipBot or updater destination already exists.");
            foreach (string name in BinaryFiles)
                CopyRequired(Path.Combine(PackageRoot, "bin", name), Path.Combine(paths.TipBotRoot, "bin", name));
            foreach (string name in RuntimeFiles)
                CopyRequired(Path.Combine(PackageRoot, name.Replace('/', Path.DirectorySeparatorChar)),
                    Path.Combine(paths.TipBotRoot, name.Replace('/', Path.DirectorySeparatorChar)));
            foreach (string name in new[] { "TipBotUpdater.exe", "TipBotUpdater.exe.config" })
                CopyRequired(Path.Combine(PackageRoot, "updater", name), Path.Combine(paths.UpdaterRoot, name));
            string settings = Path.Combine(PackageRoot, "config", "settings.json");
            Dictionary<string, object> config = Json.ReadObject(settings);
            string nameValue = SetupValidation.ChannelName(channelName);
            config["streamerName"] = nameValue;
            string destination = Path.Combine(paths.TipBotRoot, "config", "settings.json");
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            Json.WriteAtomic(destination, config, false);
            Directory.CreateDirectory(Path.Combine(paths.TipBotRoot, "data", "avatars"));
        }

        private static void CopyRequired(string source, string destination)
        {
            if (!File.Exists(source)) throw new InstallerException("TipBot payload file is missing: " + Path.GetFileName(source));
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            File.Copy(source, destination, false);
        }

        private static void VerifyManifest(string archive)
        {
            string manifest = SafeZip.Ascii(SafeZip.ReadEntry(archive, "TipBot/MANIFEST.sha256", 1024 * 1024));
            if (manifest.Length == 0 || manifest[manifest.Length - 1] != '\n' || manifest.IndexOf('\r') >= 0)
                throw new InstallerException("TipBot manifest format is invalid.");
            string extraction = Path.Combine(Path.GetDirectoryName(archive), "verify");
            SafeZip.Extract(archive, extraction, 256, 128L * 1024 * 1024);
            string root = Path.Combine(extraction, "TipBot");
            var actual = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string path in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            {
                string relative = path.Substring(root.Length + 1).Replace(Path.DirectorySeparatorChar, '/');
                if (relative != "MANIFEST.sha256") actual.Add(relative, SafeZip.HashFile(path));
            }
            string[] lines = manifest.Substring(0, manifest.Length - 1).Split('\n');
            if (lines.Length != actual.Count) throw new InstallerException("TipBot manifest file list is incomplete.");
            foreach (string line in lines)
            {
                if (line.Length < 68 || line[64] != ' ' || line[65] != ' ') throw new InstallerException("TipBot manifest line is malformed.");
                string digest = line.Substring(0, 64);
                string name = line.Substring(66);
                string actualDigest;
                if (!actual.TryGetValue(name, out actualDigest) || digest != actualDigest)
                    throw new InstallerException("TipBot manifest digest mismatch.");
            }
            string deterministic = string.Join("\n", actual.OrderBy(v => v.Key, StringComparer.Ordinal)
                .Select(v => v.Value + "  " + v.Key)) + "\n";
            if (manifest != deterministic) throw new InstallerException("TipBot manifest is not deterministic.");
        }

        public void Dispose()
        {
            try { if (Directory.Exists(WorkRoot)) Directory.Delete(WorkRoot, true); } catch { }
        }
    }
}
