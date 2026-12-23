using System;
using System.IO;

namespace TipBotInstaller.Tests
{
    internal static class PayloadTests
    {
        internal static void ValidDeploy()
        {
            using (var temporary = new DisposableDirectory())
            using (PayloadPackage payload = PayloadPackage.Open())
            {
                InstallPaths paths = InstallPaths.From(Path.Combine(temporary.Path, "install"));
                payload.Deploy(paths, "TEST_CHANNEL");
                foreach (string path in new[]
                {
                    paths.HostExe.Replace(paths.HostExe, Path.Combine(paths.AppRoot, "missing-host")),
                    Path.Combine(paths.TipBotRoot, "bin", "TipBot.dll"),
                    Path.Combine(paths.TipBotRoot, "overlay", "index.html"),
                    Path.Combine(paths.TipBotRoot, "admin", "index.html"),
                    Path.Combine(paths.TipBotRoot, "assets", "Ui_coins.mp3"),
                    Path.Combine(paths.UpdaterRoot, "TipBotUpdater.exe")
                })
                {
                    if (path.EndsWith("missing-host", StringComparison.Ordinal))
                        Assert.True(!File.Exists(path), "Host deployment must remain a separate verified step.");
                    else Assert.True(File.Exists(path), "Payload file missing: " + path);
                }
                string settingsPath = Path.Combine(paths.TipBotRoot, "config", "settings.json");
                string settings = File.ReadAllText(settingsPath);
                Assert.True(settings.Contains("TEST_CHANNEL"), "Channel name was not written.");
                byte[] settingsBytes = File.ReadAllBytes(settingsPath);
                Assert.True(settingsBytes.Length > 3 && !(settingsBytes[0] == 0xef && settingsBytes[1] == 0xbb && settingsBytes[2] == 0xbf),
                    "TipBot runtime config must remain UTF-8 without BOM.");
                Assert.True(!File.Exists(Path.Combine(paths.TipBotRoot, "data", "tipbot.db")), "Payload created runtime data.");
            }
        }
    }
}
