using System;
using System.Collections.Generic;
using System.IO;

namespace TipBotUpdater.Tests
{
    internal static class BackupAndRollbackTests
    {
        internal static void RetentionSixToFive()
        {
            using (DisposableDirectory temp = new DisposableDirectory())
            {
                InstallPaths paths = InstallPaths.FromInstallRoot(Path.Combine(temp.Path, "instance"));
                var backups = new List<string>();
                DateTime baseline = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                for (int i = 0; i < 6; i++)
                {
                    string backup = paths.AutoBackupDirectory(baseline.AddMinutes(i), Guid.NewGuid());
                    CreateBackupShape(backup);
                    BackupRetention.MarkSuccessful(paths, backup, "2.0.0");
                    backups.Add(backup);
                }
                string manual = Path.Combine(paths.AutoBackupsRoot, "manual-before-update");
                string failed = paths.AutoBackupDirectory(baseline.AddMinutes(10), Guid.NewGuid());
                string sqlite = Path.Combine(paths.AutoBackupsRoot, "20260101-000000-0000000-sqlite");
                string foreign = Path.Combine(paths.AutoBackupsRoot, "foreign");
                CreateBackupShape(manual);
                CreateBackupShape(failed);
                CreateBackupShape(sqlite);
                CreateBackupShape(foreign);
                File.WriteAllText(Path.Combine(manual, "keep.txt"), "keep");
                int deleted = BackupRetention.PruneSuccessful(paths, 5);
                Assert.Equal("1", deleted.ToString());
                Assert.True(!Directory.Exists(backups[0]), "Oldest successful automatic backup was not pruned.");
                for (int i = 1; i < backups.Count; i++)
                    Assert.True(Directory.Exists(backups[i]), "One of newest five successful backups was removed.");
                Assert.True(Directory.Exists(manual) && File.Exists(Path.Combine(manual, "keep.txt")), "Manual backup changed.");
                Assert.True(Directory.Exists(failed), "Failed automatic backup was not retained.");
                Assert.True(Directory.Exists(sqlite) && Directory.Exists(foreign), "Foreign/SQLite backup was removed.");
            }
        }

        internal static void RollbackUsesAppAndAutoBackupPaths()
        {
            using (DisposableDirectory temp = new DisposableDirectory())
            {
                InstallPaths paths = InstallPaths.FromInstallRoot(Path.Combine(temp.Path, "instance"));
                string work = Path.Combine(paths.UpdatesRoot, Guid.NewGuid().ToString("D"));
                Directory.CreateDirectory(work);
                Directory.CreateDirectory(paths.DataRoot);
                Directory.CreateDirectory(paths.TipBotRoot);
                File.WriteAllText(Path.Combine(paths.DataRoot, "state.txt"), "new-live");
                File.WriteAllText(Path.Combine(paths.TipBotRoot, "runtime.txt"), "new-live");
                string backup = paths.AutoBackupDirectory(DateTime.UtcNow, Guid.NewGuid());
                CreateBackupShape(backup);
                File.WriteAllText(Path.Combine(backup, "data", "state.txt"), "old-backup");
                File.WriteAllText(Path.Combine(backup, "TipBot", "runtime.txt"), "old-backup");
                string preserved = FileOperations.PreservedAvatarPath(work);
                Directory.CreateDirectory(Path.GetDirectoryName(preserved));
                File.WriteAllBytes(preserved, new byte[] { 9, 8, 7 });
                RollbackOperations.RestoreDataAndTipBot(paths, work, backup);
                Assert.Equal("old-backup", File.ReadAllText(Path.Combine(paths.AppRoot, "data", "state.txt")));
                Assert.Equal("old-backup", File.ReadAllText(Path.Combine(paths.AppRoot, "TipBot", "runtime.txt")));
                Assert.Equal("new-live", File.ReadAllText(Path.Combine(work, "rollback-old", "data", "state.txt")));
                Assert.Equal("9", File.ReadAllBytes(paths.LiveAvatar)[0].ToString());
                Assert.Equal(paths.AutoBackupsRoot, Path.GetDirectoryName(backup));
                Assert.True(!backup.StartsWith(work + "\\", StringComparison.OrdinalIgnoreCase), "Rollback backup remains in work root.");
                Assert.Throws(() => RollbackOperations.RestoreDataAndTipBot(paths, work, Path.Combine(work, "backup")));
            }
        }

        private static void CreateBackupShape(string path)
        {
            Directory.CreateDirectory(Path.Combine(path, "data"));
            Directory.CreateDirectory(Path.Combine(path, "TipBot"));
        }
    }
}
