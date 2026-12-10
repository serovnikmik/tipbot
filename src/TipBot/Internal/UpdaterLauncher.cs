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
        internal const string UpdaterPath = @"C:\Streamer.bot\TipBot\updater\TipBotUpdater.exe";
        internal const string UpdaterWorkingDirectory = @"C:\Streamer.bot\TipBot\updater";

        private static readonly Func<string, bool> DefaultFileExists = File.Exists;
        private static readonly Func<ProcessStartInfo, bool> DefaultProcessStarter = StartProcess;
        private static Func<string, bool> _fileExists = DefaultFileExists;
        private static Func<ProcessStartInfo, bool> _processStarter = DefaultProcessStarter;
        private static int _applyStarted;

        internal static UpdaterLaunchOutcome Apply(string version)
        {
            if (Interlocked.CompareExchange(ref _applyStarted, 1, 0) != 0)
                return UpdaterLaunchOutcome.AlreadyRunning;

            bool launched = false;
            try
            {
                if (!_fileExists(UpdaterPath)) return UpdaterLaunchOutcome.MissingUpdater;
                var startInfo = new ProcessStartInfo
                {
                    FileName = UpdaterPath,
                    Arguments = version,
                    WorkingDirectory = UpdaterWorkingDirectory,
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
            Func<ProcessStartInfo, bool> processStarter)
        {
            if (fileExists == null) throw new ArgumentNullException("fileExists");
            if (processStarter == null) throw new ArgumentNullException("processStarter");
            _fileExists = fileExists;
            _processStarter = processStarter;
            Interlocked.Exchange(ref _applyStarted, 0);
        }

        internal static void ResetForTests()
        {
            _fileExists = DefaultFileExists;
            _processStarter = DefaultProcessStarter;
            Interlocked.Exchange(ref _applyStarted, 0);
        }

        private static bool StartProcess(ProcessStartInfo startInfo)
        {
            using (Process process = Process.Start(startInfo)) return process != null;
        }
    }
}
