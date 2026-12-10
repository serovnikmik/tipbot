using System;
using System.Globalization;
using System.IO;

namespace TipBotUpdater
{
    internal sealed class UpdateException : Exception
    {
        public UpdateException(string message) : base(message) { }
        public UpdateException(string message, Exception inner) : base(message, inner) { }
    }

    public sealed class InstallPaths
    {
        public const string DefaultInstallRoot = @"C:\TipStreamers.bot";
        internal const string AvatarRelativePath = @"assets\rakiyana_avatar_icon.png";

        private InstallPaths(string installRoot)
        {
            InstallRoot = ValidateInstallRoot(installRoot);
            AppRoot = Path.Combine(InstallRoot, "app");
            DataRoot = Path.Combine(AppRoot, "data");
            TipBotRoot = Path.Combine(AppRoot, "TipBot");
            UpdatesRoot = Path.Combine(InstallRoot, "updates");
            AutoBackupsRoot = Path.Combine(InstallRoot, "backups", "updates");
            LogsRoot = Path.Combine(InstallRoot, "logs");
            UpdaterRoot = Path.Combine(InstallRoot, "updater");
            UpdaterExe = Path.Combine(UpdaterRoot, "TipBotUpdater.exe");
            HostExe = Path.Combine(AppRoot, "Streamer.bot.exe");
            LiveAvatar = Path.Combine(TipBotRoot, AvatarRelativePath);
        }

        public string InstallRoot { get; private set; }
        public string AppRoot { get; private set; }
        public string DataRoot { get; private set; }
        public string TipBotRoot { get; private set; }
        public string UpdatesRoot { get; private set; }
        public string AutoBackupsRoot { get; private set; }
        public string LogsRoot { get; private set; }
        public string UpdaterRoot { get; private set; }
        public string UpdaterExe { get; private set; }
        public string HostExe { get; private set; }
        public string LiveAvatar { get; private set; }

        public static InstallPaths CreateDefault() { return new InstallPaths(DefaultInstallRoot); }
        public static InstallPaths FromInstallRoot(string installRoot) { return new InstallPaths(installRoot); }

        public static InstallPaths FromInitialUpdater(string currentExe)
        {
            string exe = FullPath(currentExe, "Initial updater path is invalid.");
            if (!string.Equals(Path.GetFileName(exe), "TipBotUpdater.exe", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(Path.GetDirectoryName(exe)), "updater", StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("Initial updater must be located at InstallRoot\\updater\\TipBotUpdater.exe.");
            string installRoot = Path.GetDirectoryName(Path.GetDirectoryName(exe));
            InstallPaths paths = new InstallPaths(installRoot);
            if (!string.Equals(exe, paths.UpdaterExe, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("Initial updater path does not match its derived instance.");
            return paths;
        }

        public static InstallPaths FromRunner(string workRoot, string currentExe)
        {
            string work = FullPath(workRoot, "Runner work path is invalid.").TrimEnd(Path.DirectorySeparatorChar);
            Guid id;
            if (!Guid.TryParseExact(Path.GetFileName(work), "D", out id) ||
                !string.Equals(Path.GetFileName(Path.GetDirectoryName(work)), "updates", StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("Runner work directory must be InstallRoot\\updates\\<guid>.");
            string installRoot = Path.GetDirectoryName(Path.GetDirectoryName(work));
            InstallPaths paths = new InstallPaths(installRoot);
            if (!string.Equals(Path.GetDirectoryName(work), paths.UpdatesRoot, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("Runner work directory is outside the derived updates root.");
            string expectedExe = Path.Combine(work, "runner", "TipBotUpdater.exe");
            if (!string.Equals(FullPath(currentExe, "Runner executable path is invalid."), expectedExe, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("Runner executable must be located at updates\\<guid>\\runner\\TipBotUpdater.exe.");
            return paths;
        }

        internal string NewAutoBackupDirectory()
        {
            return AutoBackupDirectory(DateTime.UtcNow, Guid.NewGuid());
        }

        internal string AutoBackupDirectory(DateTime timestampUtc, Guid id)
        {
            string name = timestampUtc.ToUniversalTime().ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture) +
                          "-" + id.ToString("N");
            return Path.Combine(AutoBackupsRoot, name);
        }

        private static string ValidateInstallRoot(string installRoot)
        {
            string full = FullPath(installRoot, "InstallRoot is invalid.").TrimEnd(Path.DirectorySeparatorChar);
            string volume = Path.GetPathRoot(full).TrimEnd(Path.DirectorySeparatorChar);
            if (!Path.IsPathRooted(full) || string.Equals(full, volume, StringComparison.OrdinalIgnoreCase) || full.Length == 0)
                throw new UpdateException("InstallRoot must be a non-volume-root absolute directory.");
            return full;
        }

        private static string FullPath(string path, string error)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !string.Equals(path, path.Trim(), StringComparison.Ordinal) || !Path.IsPathRooted(path))
                    throw new UpdateException(error);
                return Path.GetFullPath(path);
            }
            catch (UpdateException) { throw; }
            catch (Exception ex) { throw new UpdateException(error, ex); }
        }
    }

    internal static class UpdateSettings
    {
        internal const string PowerShellExe = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
        internal const int HostStopTimeoutMilliseconds = 90000;
        internal const int UpdateScriptTimeoutMilliseconds = 600000;
        internal const int HealthTimeoutMilliseconds = 120000;
    }
}
