using System;
using System.IO;

namespace TipBotUpdater
{
    internal sealed class UpdateCoordinator
    {
        private readonly InstallPaths _paths;
        private readonly string _workRoot;
        private readonly string _autoBackupDirectory;
        private readonly StableVersion _expected;
        private readonly UpdateJournal _journal;
        private readonly HostController _host;
        private bool _shutdownRequested;
        private bool _writesStarted;
        private bool _healthSucceeded;

        internal UpdateCoordinator(InstallPaths paths, string workRoot, StableVersion expected)
        {
            _paths = paths;
            _workRoot = workRoot;
            _autoBackupDirectory = paths.NewAutoBackupDirectory();
            _expected = expected;
            _journal = new UpdateJournal(paths, workRoot);
            _host = new HostController(paths);
        }

        internal int Run()
        {
            try
            {
                _journal.Write("Downloading", _expected.Canonical, "Resolving exact stable release assets.");
                DownloadClient client = new DownloadClient();
                ReleaseDownload release = ReleaseClient.ResolveLatest(client, _expected);
                string checksumText = client.DownloadString(release.ChecksumUrl, 4096, "application/octet-stream");
                string expectedHash = ChecksumSidecar.Parse(checksumText, _expected.PackageFileName);
                string zipPath = Path.Combine(_workRoot, _expected.PackageFileName);
                string partPath = zipPath + ".part";
                string actualHash;
                try { actualHash = client.DownloadFile(release.ZipUrl, partPath, 64 * 1024 * 1024, "application/octet-stream"); }
                catch { if (File.Exists(partPath)) File.Delete(partPath); throw; }
                if (!string.Equals(actualHash, expectedHash, StringComparison.Ordinal))
                    throw new UpdateException("Downloaded release ZIP SHA256 does not match its exact sidecar.");
                File.Move(partPath, zipPath);
                _journal.Write("Validating", _expected.Canonical, "Release ZIP hash verified; validating and extracting outside live.");
                string packageRoot = PackageVerifier.ValidateAndExtract(zipPath, _expected.Canonical, Path.Combine(_workRoot, "extracted"));
                FileOperations.PreserveAvatar(_paths, _workRoot);
                _journal.Write("StoppingHost", _expected.Canonical, "Custom avatar preserved; requesting graceful host close.");
                _shutdownRequested = true;
                _host.StopGracefully();
                _journal.Write("Deploying", _expected.Canonical, "Host closed; running extracted NoStart update with automatic full backup.");
                _writesStarted = true;
                UpdateScriptRunner.Run(_paths, packageRoot, _autoBackupDirectory);
                FileOperations.RestoreAvatar(_paths, _workRoot);
                _journal.Write("StartingHost", _expected.Canonical, "Deployment and avatar restore completed; starting updated host.");
                _host.Start();
                HealthChecker.WaitUntilHealthy(_expected.Canonical);
                _healthSucceeded = true;
                BackupRetention.MarkSuccessful(_paths, _autoBackupDirectory, _expected.Canonical);
                BackupRetention.PruneSuccessful(_paths, 5);
                _journal.Write("Succeeded", _expected.Canonical, "Updated host healthy; automatic backup marked successful and retention applied.");
                return 0;
            }
            catch (Exception ex)
            {
                string detail = SafeDetail(ex);
                if (_healthSucceeded)
                {
                    _journal.Write("PostSuccessFailed", _expected.Canonical, detail + " Host remains healthy; no rollback after housekeeping failure.");
                    return 1;
                }
                if (_writesStarted) return RecoverAfterWrites(detail);
                if (_shutdownRequested && !_host.IsRunning())
                {
                    try
                    {
                        _host.Start();
                        _journal.Write("Failed", _expected.Canonical, detail + " Old host restarted; no rollback required.");
                    }
                    catch (Exception restart)
                    {
                        _journal.Write("Failed", _expected.Canonical, detail + " Old host restart failed: " + SafeDetail(restart));
                    }
                }
                else _journal.Write("Failed", _expected.Canonical, detail + " No live deployment rollback performed.");
                return 1;
            }
        }

        private int RecoverAfterWrites(string originalDetail)
        {
            try
            {
                _journal.Write("RollingBack", _expected.Canonical, originalDetail + " Restoring data and TipBot together from automatic full backup.");
                _host.StopGracefully();
                string oldVersion = RollbackOperations.ReadBackupVersion(_paths, _autoBackupDirectory);
                RollbackOperations.RestoreDataAndTipBot(_paths, _workRoot, _autoBackupDirectory);
                _host.Start();
                HealthChecker.WaitUntilHealthy(oldVersion);
                _journal.Write("FailedRolledBack", _expected.Canonical, originalDetail + " Old host restored and healthy; failed backup retained.");
            }
            catch (Exception recovery)
            {
                _journal.Write("FailedRecovery", _expected.Canonical,
                    originalDetail + " Rollback/restart/health failure: " + SafeDetail(recovery));
            }
            return 1;
        }

        private static string SafeDetail(Exception ex)
        {
            UpdateException safe = ex as UpdateException;
            return safe != null ? safe.Message : "Unexpected " + ex.GetType().Name + ".";
        }
    }
}
