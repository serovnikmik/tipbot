using System;
using System.IO;

namespace TipBotUpdater
{
    internal static class RollbackOperations
    {
        internal static string ReadBackupVersion(string workRoot)
        {
            string sb = Path.Combine(workRoot, "backup", "TipBot", "streamerbot", "tipbot.sb");
            return PackageVerifier.ReadSbVersion(sb);
        }

        internal static void RestoreDataAndTipBot(string workRoot)
        {
            string backup = Path.Combine(workRoot, "backup");
            string backupData = Path.Combine(backup, "data");
            string backupTipBot = Path.Combine(backup, "TipBot");
            if (!Directory.Exists(backupData) || !Directory.Exists(backupTipBot))
                throw new UpdateException("Full data and TipBot backup is missing.");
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
            string stagedAvatar = Path.Combine(stagedTipBot, UpdatePaths.AvatarRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(stagedAvatar));
            File.Copy(FileOperations.PreservedAvatarPath(workRoot), stagedAvatar, true);
            Directory.CreateDirectory(old);
            Directory.CreateDirectory(incomplete);
            bool dataOld = false, tipBotOld = false, dataNew = false, tipBotNew = false;
            try
            {
                MoveRequired(UpdatePaths.DataRoot, Path.Combine(old, "data"));
                dataOld = true;
                MoveRequired(UpdatePaths.TipBotRoot, Path.Combine(old, "TipBot"));
                tipBotOld = true;
                Directory.Move(stagedData, UpdatePaths.DataRoot);
                dataNew = true;
                Directory.Move(stagedTipBot, UpdatePaths.TipBotRoot);
                tipBotNew = true;
            }
            catch (Exception original)
            {
                try
                {
                    if (tipBotNew && Directory.Exists(UpdatePaths.TipBotRoot))
                        Directory.Move(UpdatePaths.TipBotRoot, Path.Combine(incomplete, "TipBot"));
                    if (dataNew && Directory.Exists(UpdatePaths.DataRoot))
                        Directory.Move(UpdatePaths.DataRoot, Path.Combine(incomplete, "data"));
                    if (tipBotOld && Directory.Exists(Path.Combine(old, "TipBot")))
                        Directory.Move(Path.Combine(old, "TipBot"), UpdatePaths.TipBotRoot);
                    if (dataOld && Directory.Exists(Path.Combine(old, "data")))
                        Directory.Move(Path.Combine(old, "data"), UpdatePaths.DataRoot);
                }
                catch (Exception compensation)
                {
                    throw new UpdateException("Rollback swap failed and could not be fully compensated; retained work copies require manual recovery.",
                        new AggregateException(original, compensation));
                }
                throw new UpdateException("Rollback swap failed; original live directories were restored.", original);
            }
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
