using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace TipBotUpdater
{
    internal sealed class HostController
    {
        private readonly InstallPaths _paths;

        internal HostController(InstallPaths paths) { _paths = paths; }

        internal bool IsRunning() { return FindExactProcesses().Count != 0; }

        internal void StopGracefully()
        {
            List<Process> processes = FindExactProcesses();
            if (processes.Count == 0) return;
            Stopwatch elapsed = Stopwatch.StartNew();
            try
            {
                foreach (Process process in processes)
                {
                    if (process.HasExited) continue;
                    if (!process.CloseMainWindow())
                        throw new UpdateException("Streamer.bot did not accept a graceful close request.");
                }
                foreach (Process process in processes)
                {
                    if (process.HasExited) continue;
                    int remaining = UpdateSettings.HostStopTimeoutMilliseconds - (int)Math.Min(int.MaxValue, elapsed.ElapsedMilliseconds);
                    if (remaining <= 0 || !process.WaitForExit(remaining))
                        throw new UpdateException("Streamer.bot did not close within the bounded graceful wait.");
                }
            }
            finally { foreach (Process process in processes) process.Dispose(); }
            if (IsRunning()) throw new UpdateException("An exact Streamer.bot host process is still running.");
        }

        internal void Start()
        {
            if (!File.Exists(_paths.HostExe)) throw new UpdateException("Exact Streamer.bot executable is missing.");
            if (IsRunning()) return;
            ProcessStartInfo start = new ProcessStartInfo
            {
                FileName = _paths.HostExe,
                WorkingDirectory = _paths.AppRoot,
                UseShellExecute = true
            };
            using (Process process = Process.Start(start))
                if (process == null) throw new UpdateException("Unable to start the exact Streamer.bot host.");
        }

        private List<Process> FindExactProcesses()
        {
            List<Process> result = new List<Process>();
            foreach (Process process in Process.GetProcessesByName("Streamer.bot"))
            {
                try
                {
                    string path;
                    try { path = Path.GetFullPath(process.MainModule.FileName); }
                    catch (Exception ex) { throw new UpdateException("Cannot verify a Streamer.bot process path.", ex); }
                    if (string.Equals(path, _paths.HostExe, StringComparison.OrdinalIgnoreCase)) result.Add(process);
                    else process.Dispose();
                }
                    catch { process.Dispose(); throw; }
            }
            return result;
        }
    }

    internal static class UpdateScriptRunner
    {
        internal static string BuildArguments(InstallPaths paths, string script, string backupRoot)
        {
            return "-NoProfile -ExecutionPolicy Bypass -File " + SelfRelocator.QuoteArgument(script) +
                   " -InstallRoot " + SelfRelocator.QuoteArgument(paths.InstallRoot) +
                   " -NoStart -BackupRoot " + SelfRelocator.QuoteArgument(backupRoot);
        }

        internal static void Run(InstallPaths paths, string packageRoot, string backupRoot)
        {
            string script = Path.Combine(packageRoot, "tools", "update_tipbot.ps1");
            if (!File.Exists(UpdateSettings.PowerShellExe) || !File.Exists(script))
                throw new UpdateException("Fixed PowerShell or extracted update script is missing.");
            ProcessStartInfo start = new ProcessStartInfo
            {
                FileName = UpdateSettings.PowerShellExe,
                Arguments = BuildArguments(paths, script, backupRoot),
                WorkingDirectory = packageRoot,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (Process process = new Process())
            {
                process.StartInfo = start;
                process.OutputDataReceived += delegate { };
                process.ErrorDataReceived += delegate { };
                if (!process.Start()) throw new UpdateException("Unable to start the extracted update script.");
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                if (!process.WaitForExit(UpdateSettings.UpdateScriptTimeoutMilliseconds))
                {
                    try { process.Kill(); } catch { }
                    process.WaitForExit();
                    throw new UpdateException("Update script exceeded its bounded execution time.");
                }
                process.WaitForExit();
                if (process.ExitCode != 0) throw new UpdateException("Extracted update script returned a failure exit code.");
            }
        }
    }
}
