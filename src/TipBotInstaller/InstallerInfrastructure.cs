using System;
using System.IO;

namespace TipBotInstaller
{
    internal sealed class InstallerException : Exception
    {
        internal InstallerException(string message) : base(message) { }
        internal InstallerException(string message, Exception inner) : base(message, inner) { }
    }

    internal sealed class InstallPaths
    {
        internal const string DefaultInstallRoot = @"C:\TipStreamers.bot";

        private InstallPaths(string installRoot)
        {
            if (string.IsNullOrWhiteSpace(installRoot) || !Path.IsPathRooted(installRoot))
                throw new InstallerException("Install root must be an absolute directory.");
            InstallRoot = Path.GetFullPath(installRoot).TrimEnd(Path.DirectorySeparatorChar);
            string volume = Path.GetPathRoot(InstallRoot).TrimEnd(Path.DirectorySeparatorChar);
            if (string.Equals(InstallRoot, volume, StringComparison.OrdinalIgnoreCase))
                throw new InstallerException("Install root cannot be a volume root.");
            AppRoot = Path.Combine(InstallRoot, "app");
            DataRoot = Path.Combine(AppRoot, "data");
            TipBotRoot = Path.Combine(AppRoot, "TipBot");
            UpdaterRoot = Path.Combine(InstallRoot, "updater");
            BackupsRoot = Path.Combine(InstallRoot, "backups", "manual");
            WorkRoot = Path.Combine(InstallRoot, "updates", "installer");
            LogsRoot = Path.Combine(InstallRoot, "logs");
            HostExe = Path.Combine(AppRoot, "Streamer.bot.exe");
        }

        internal string InstallRoot { get; private set; }
        internal string AppRoot { get; private set; }
        internal string DataRoot { get; private set; }
        internal string TipBotRoot { get; private set; }
        internal string UpdaterRoot { get; private set; }
        internal string BackupsRoot { get; private set; }
        internal string WorkRoot { get; private set; }
        internal string LogsRoot { get; private set; }
        internal string HostExe { get; private set; }

        internal static InstallPaths CreateDefault() { return new InstallPaths(DefaultInstallRoot); }
        internal static InstallPaths From(string installRoot) { return new InstallPaths(installRoot); }
        internal static InstallPaths ForDriveRoot(string driveRoot)
        {
            string full = Path.GetFullPath(driveRoot);
            if (!string.Equals(full, Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase))
                throw new InstallerException("Select a drive root, not a nested installation directory.");
            return new InstallPaths(Path.Combine(full, "TipStreamers.bot"));
        }
    }

    internal static class SetupValidation
    {
        internal static string ChannelName(string value)
        {
            string name = value == null ? "" : value.Trim();
            if (name.Length == 0 || name.Length > 100 || name.IndexOf('\0') >= 0)
                throw new InstallerException("Channel display name must contain 1 to 100 characters.");
            return name;
        }
        internal static string DonationAlertsUrl(string value)
        {
            string url = (value ?? "").Replace("\u200B", "").Replace("\u200E", "")
                .Replace("\u200F", "").Replace("\uFEFF", "").Trim();
            if (url.Length == 0) return "";
            if (url.Length > 2048) throw new InstallerException("DonationAlerts Group 1 URL is too long.");
            foreach (char c in url)
                if (char.IsWhiteSpace(c) || char.IsControl(c))
                    throw new InstallerException("DonationAlerts Group 1 URL contains spaces or line breaks. Paste the complete link without spaces.");
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                throw new InstallerException("Use a complete DonationAlerts Group 1 URL beginning with https:// and including /widget/alerts?group_id=...&token=...");
            return url;
        }
    }

    internal sealed class ObsConnectionSettings
    {
        internal ObsConnectionSettings(string host, int port, string password)
        {
            if (string.IsNullOrWhiteSpace(host) || !string.Equals(host, host.Trim(), StringComparison.Ordinal)
                || host.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                throw new InstallerException("OBS host is invalid.");
            if (host != "127.0.0.1" && !string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
                throw new InstallerException("The installer supports OBS on this computer only.");
            if (port < 1 || port > 65535) throw new InstallerException("OBS port is invalid.");
            if (password != null && password.Length > 256) throw new InstallerException("OBS password is too long.");
            Host = host == "localhost" ? "127.0.0.1" : host;
            Port = port;
            Password = password ?? "";
        }

        internal string Host { get; private set; }
        internal int Port { get; private set; }
        internal string Password { get; private set; }
    }
}
