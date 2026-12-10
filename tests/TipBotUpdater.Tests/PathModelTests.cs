using System;
using System.IO;
using System.Linq;

namespace TipBotUpdater.Tests
{
    internal static class PathModelTests
    {
        internal static void DerivedPaths()
        {
            InstallPaths defaults = InstallPaths.CreateDefault();
            Assert.Equal(@"C:\TipStreamers.bot", defaults.InstallRoot);
            Assert.Equal(@"C:\TipStreamers.bot\app", defaults.AppRoot);
            Assert.Equal(@"C:\TipStreamers.bot\app\data", defaults.DataRoot);
            Assert.Equal(@"C:\TipStreamers.bot\app\TipBot", defaults.TipBotRoot);
            Assert.Equal(@"C:\TipStreamers.bot\app\Streamer.bot.exe", defaults.HostExe);
            Assert.Equal(@"C:\TipStreamers.bot\updates", defaults.UpdatesRoot);
            Assert.Equal(@"C:\TipStreamers.bot\backups\updates", defaults.AutoBackupsRoot);
            Assert.Equal(@"C:\TipStreamers.bot\logs", defaults.LogsRoot);
            Assert.Equal(@"C:\TipStreamers.bot\updater\TipBotUpdater.exe", defaults.UpdaterExe);
            Assert.True(!defaults.UpdaterRoot.StartsWith(defaults.AppRoot + "\\", StringComparison.OrdinalIgnoreCase),
                "Root updater must remain outside normal app deployment.");
            using (DisposableDirectory temp = new DisposableDirectory())
            {
                string root = Path.Combine(temp.Path, "Instance With Spaces");
                string exe = Path.Combine(root, "updater", "TipBotUpdater.exe");
                InstallPaths paths = InstallPaths.FromInitialUpdater(exe);
                Assert.Equal(root, paths.InstallRoot);
                Assert.Equal(exe, paths.UpdaterExe);
                Assert.Equal(Path.Combine(paths.TipBotRoot, "assets", "rakiyana_avatar_icon.png"), paths.LiveAvatar);
                string backup = paths.AutoBackupDirectory(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), Guid.Empty);
                Assert.Equal(paths.AutoBackupsRoot, Path.GetDirectoryName(backup));
                Assert.True(BackupRetention.IsRecognizedDirectoryName(Path.GetFileName(backup)), "Automatic backup name not recognized.");
            }
            Assert.Throws(() => InstallPaths.FromInitialUpdater(@"C:\TipStreamers.bot\TipBotUpdater.exe"));
            Assert.Throws(() => InstallPaths.FromInstallRoot(@"C:\"));
        }

        internal static void RunnerValidation()
        {
            using (DisposableDirectory temp = new DisposableDirectory())
            {
                string root = Path.Combine(temp.Path, "instance");
                string work = Path.Combine(root, "updates", Guid.NewGuid().ToString("D"));
                string runner = Path.Combine(work, "runner", "TipBotUpdater.exe");
                InstallPaths paths = InstallPaths.FromRunner(work, runner);
                Assert.Equal(root, paths.InstallRoot);
                Assert.Throws(() => InstallPaths.FromRunner(work, Path.Combine(work, "TipBotUpdater.exe")));
                Assert.Throws(() => InstallPaths.FromRunner(Path.Combine(root, "updates", "not-a-guid"), runner));
                Assert.Throws(() => InstallPaths.FromRunner(Path.Combine(root, "TipBot-updates", Guid.NewGuid().ToString("D")),
                    Path.Combine(work, "runner", "TipBotUpdater.exe")));
            }
        }

        internal static void ScriptArguments()
        {
            InstallPaths paths = InstallPaths.FromInstallRoot(@"C:\Tip Instance");
            string script = Path.Combine(paths.UpdatesRoot, "work", "extracted", "TipBot", "tools", "update_tipbot.ps1");
            string backup = Path.Combine(paths.AutoBackupsRoot, "20260102-030405-0000000-" + new string('0', 32));
            string args = UpdateScriptRunner.BuildArguments(paths, script, backup);
            Assert.True(args.Contains(" -InstallRoot \"C:\\Tip Instance\""), "InstallRoot argument missing.");
            Assert.True(args.Contains(" -NoStart -BackupRoot \"" + backup + "\""), "NoStart/automatic BackupRoot arguments missing.");
            Assert.True(!args.Contains("\\updates\\work\\backup"), "Backup incorrectly located in work root.");
        }

        internal static void JournalMirror()
        {
            using (DisposableDirectory temp = new DisposableDirectory())
            {
                InstallPaths paths = InstallPaths.FromInstallRoot(Path.Combine(temp.Path, "instance"));
                string work = Path.Combine(paths.UpdatesRoot, Guid.NewGuid().ToString("D"));
                Directory.CreateDirectory(work);
                UpdateJournal journal = new UpdateJournal(paths, work);
                journal.Write("Testing", "2.0.0", "safe\r\nunsanitized-line");
                string id = Path.GetFileName(work);
                string local = File.ReadAllText(Path.Combine(work, "journal.log"));
                string mirrored = File.ReadAllText(Path.Combine(paths.LogsRoot, "TipBotUpdater-" + id + ".journal.log"));
                Assert.Equal(local, mirrored);
                Assert.True(!mirrored.Contains("\r\nunsanitized-line"), "Journal control characters injected a forged line.");
                Assert.True(File.Exists(Path.Combine(paths.LogsRoot, "TipBotUpdater-" + id + ".status.json")), "Mirrored status missing.");
            }
        }
    }
}
