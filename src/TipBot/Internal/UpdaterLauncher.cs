using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace TipBot.Internal
{
    internal enum UpdaterLaunchOutcome
    {
        Started,
        AlreadyRunning,
        MissingUpdater,
        LaunchFailed
    }

    internal static class UpdaterLauncher
    {
        private static readonly Func<string, bool> DefaultFileExists = File.Exists;
        private static readonly Func<ProcessStartInfo, bool> DefaultProcessStarter = StartProcess;
        private static Func<string, bool> _fileExists = DefaultFileExists;
        private static Func<ProcessStartInfo, bool> _processStarter = DefaultProcessStarter;
        private static Func<bool> _updaterProcessRunning = DefaultUpdaterProcessRunning;
        private static int _applyStarted;

        internal static UpdaterLaunchOutcome Apply(string updaterExePath, string version)
        {
            if (Interlocked.CompareExchange(ref _applyStarted, 1, 0) != 0)
            {
                // A failed updater can exit before host restart. Do not leave a
                // permanent launch flag in the still-running old host process.
                if (_updaterProcessRunning()) return UpdaterLaunchOutcome.AlreadyRunning;
                Interlocked.Exchange(ref _applyStarted, 0);
                if (Interlocked.CompareExchange(ref _applyStarted, 1, 0) != 0)
                    return UpdaterLaunchOutcome.AlreadyRunning;
            }

            bool launched = false;
            try
            {
                string canonicalPath;
                string workingDirectory;
                if (!TryCanonicalUpdaterPath(updaterExePath, out canonicalPath, out workingDirectory))
                    return UpdaterLaunchOutcome.LaunchFailed;
                if (!_fileExists(canonicalPath)) return UpdaterLaunchOutcome.MissingUpdater;
                var startInfo = new ProcessStartInfo
                {
                    FileName = canonicalPath,
                    Arguments = version,
                    WorkingDirectory = workingDirectory,
                    UseShellExecute = false
                };
                launched = _processStarter(startInfo);
                return launched ? UpdaterLaunchOutcome.Started : UpdaterLaunchOutcome.LaunchFailed;
            }
            catch
            {
                return UpdaterLaunchOutcome.LaunchFailed;
            }
            finally
            {
                if (!launched) Interlocked.Exchange(ref _applyStarted, 0);
            }
        }

        internal static void ConfigureForTests(Func<string, bool> fileExists,
            Func<ProcessStartInfo, bool> processStarter, Func<bool> processRunning = null)
        {
            if (fileExists == null) throw new ArgumentNullException("fileExists");
            if (processStarter == null) throw new ArgumentNullException("processStarter");
            _fileExists = fileExists;
            _processStarter = processStarter;
            _updaterProcessRunning = processRunning ?? (() => true);
            Interlocked.Exchange(ref _applyStarted, 0);
        }

        internal static void ResetForTests()
        {
            _fileExists = DefaultFileExists;
            _processStarter = DefaultProcessStarter;
            _updaterProcessRunning = DefaultUpdaterProcessRunning;
            Interlocked.Exchange(ref _applyStarted, 0);
        }

        private static bool TryCanonicalUpdaterPath(string suppliedPath, out string canonicalPath,
            out string workingDirectory)
        {
            canonicalPath = null;
            workingDirectory = null;
            try
            {
                if (string.IsNullOrWhiteSpace(suppliedPath) || !Path.IsPathRooted(suppliedPath)) return false;
                string fullPath = Path.GetFullPath(suppliedPath);
                if (!string.Equals(suppliedPath, fullPath, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(Path.GetFileName(fullPath), "TipBotUpdater.exe", StringComparison.OrdinalIgnoreCase))
                    return false;
                workingDirectory = Path.GetDirectoryName(fullPath);
                if (string.IsNullOrWhiteSpace(workingDirectory)
                    || !string.Equals(new DirectoryInfo(workingDirectory).Name, "updater", StringComparison.OrdinalIgnoreCase))
                    return false;
                canonicalPath = fullPath;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool DefaultUpdaterProcessRunning()
        {
            Process[] processes = Process.GetProcessesByName("TipBotUpdater");
            try { return processes.Length != 0; }
            finally { foreach (Process process in processes) process.Dispose(); }
        }

        private static bool StartProcess(ProcessStartInfo startInfo)
        {
            using (Process process = Process.Start(startInfo)) return process != null;
        }
    }
}
