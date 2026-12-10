using System;
using System.IO;

namespace TipBotUpdater
{
    internal static class RollbackOperations
    {
        internal static string ReadBackupVersion(InstallPaths paths, string autoBackupDirectory)
        {
            string backup = ValidateAutoBackupDirectory(paths, autoBackupDirectory);
            return PackageVerifier.ReadSbVersion(Path.Combine(backup, "TipBot", "streamerbot", "tipbot.sb"));
        }

        internal static void RestoreDataAndTipBot(InstallPaths paths, string workRoot, string autoBackupDirectory)
        {
            string backup = ValidateAutoBackupDirectory(paths, autoBackupDirectory);
            string backupData = Path.Combine(backup, "data");
            string backupTipBot = Path.Combine(backup, "TipBot");
            if (!Directory.Exists(backupData) || !Directory.Exists(backupTipBot))
                throw new UpdateException("Full data and TipBot auto backup is missing.");
            string staging = Path.Combine(workRoot, "rollback-new");
            string old = Path.Combine(workRoot, "rollback-old");
            string incomplete = Path.Combine(workRoot, "rollback-incomplete");
            EnsureAbsent(staging);
            EnsureAbsent(old);
            EnsureAbsent(incomplete);
            string stagedData = Path.Combine(staging, "data");
            string stagedTipBot = Path.Combine(staging, "TipBot");
            FileOperations.CopyDirectory(backupData, stagedData);
            FileOperations.CopyDirectory(backupTipBot, stagedTipBot);
            string stagedAvatar = Path.Combine(stagedTipBot, InstallPaths.AvatarRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(stagedAvatar));
            File.Copy(FileOperations.PreservedAvatarPath(workRoot), stagedAvatar, true);
            Directory.CreateDirectory(old);
            Directory.CreateDirectory(incomplete);
            bool dataOld = false, tipBotOld = false, dataNew = false, tipBotNew = false;
            try
            {
                MoveRequired(paths.DataRoot, Path.Combine(old, "data"));
                dataOld = true;
                MoveRequired(paths.TipBotRoot, Path.Combine(old, "TipBot"));
                tipBotOld = true;
                Directory.Move(stagedData, paths.DataRoot);
                dataNew = true;
                Directory.Move(stagedTipBot, paths.TipBotRoot);
                tipBotNew = true;
            }
            catch (Exception original)
            {
                try
                {
                    if (tipBotNew && Directory.Exists(paths.TipBotRoot))
                        Directory.Move(paths.TipBotRoot, Path.Combine(incomplete, "TipBot"));
                    if (dataNew && Directory.Exists(paths.DataRoot))
                        Directory.Move(paths.DataRoot, Path.Combine(incomplete, "data"));
                    if (tipBotOld && Directory.Exists(Path.Combine(old, "TipBot")))
                        Directory.Move(Path.Combine(old, "TipBot"), paths.TipBotRoot);
                    if (dataOld && Directory.Exists(Path.Combine(old, "data")))
                        Directory.Move(Path.Combine(old, "data"), paths.DataRoot);
                }
                catch (Exception compensation)
                {
                    throw new UpdateException("Rollback swap failed and could not be fully compensated; retained work copies require manual recovery.",
                        new AggregateException(original, compensation));
                }
                throw new UpdateException("Rollback swap failed; original live directories were restored.", original);
            }
        }

        private static string ValidateAutoBackupDirectory(InstallPaths paths, string autoBackupDirectory)
        {
            string backup = Path.GetFullPath(autoBackupDirectory).TrimEnd(Path.DirectorySeparatorChar);
            if (!string.Equals(Path.GetDirectoryName(backup), paths.AutoBackupsRoot, StringComparison.OrdinalIgnoreCase) ||
                !BackupRetention.IsRecognizedDirectoryName(Path.GetFileName(backup)))
                throw new UpdateException("Rollback backup is outside the recognized automatic backup root.");
            return backup;
        }

        private static void MoveRequired(string source, string destination)
        {
            if (!Directory.Exists(source)) throw new UpdateException("Required live directory is missing during rollback.");
            Directory.Move(source, destination);
        }

        private static void EnsureAbsent(string path)
        {
            if (Directory.Exists(path) || File.Exists(path)) throw new UpdateException("Rollback staging path already exists.");
        }
    }
}
