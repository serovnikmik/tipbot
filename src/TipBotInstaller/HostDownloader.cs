using System;
using System.IO;
using System.Net;

namespace TipBotInstaller
{
    internal static class HostDownloader
    {
        internal const string Version = "1.0.7";
        internal const string DownloadUrl = "https://streamer.bot/api/releases/streamer.bot/1.0.7/download";
        internal const string ExpectedSha256 = "47a4e56f7a8a3e5f09ec16a5ba14c50e034dd98d67d2dc1ec89a671994c1f5c5";
        internal const int ExpectedBytes = 28304542;

        internal static void DownloadAndExtract(string workRoot, string appRoot)
        {
            if (Directory.Exists(appRoot) || File.Exists(appRoot))
                throw new InstallerException("Streamer.bot destination already exists.");
            Directory.CreateDirectory(workRoot);
            string archive = Path.Combine(workRoot, "Streamer.bot-x64-1.0.7.zip");
            Download(new Uri(DownloadUrl), archive, 0);
            if (new FileInfo(archive).Length != ExpectedBytes
                || !string.Equals(SafeZip.HashFile(archive), ExpectedSha256, StringComparison.Ordinal))
                throw new InstallerException("Downloaded Streamer.bot 1.0.7 checksum or size differs from the official release.");
            SafeZip.Extract(archive, appRoot, 256, 128L * 1024 * 1024);
            if (!File.Exists(Path.Combine(appRoot, "Streamer.bot.exe")))
                throw new InstallerException("Official Streamer.bot executable is missing after extraction.");
        }

        private static void Download(Uri uri, string destination, int redirects)
        {
            ValidateUri(uri, redirects);
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.Method = "GET";
            request.AllowAutoRedirect = false;
            request.Timeout = 20000;
            request.ReadWriteTimeout = 60000;
            request.UserAgent = "TipStreamersSetup/1";
            request.Proxy = null;
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                int status = (int)response.StatusCode;
                if (status >= 300 && status <= 399)
                {
                    if (redirects >= 5 || string.IsNullOrEmpty(response.Headers["Location"]))
                        throw new InstallerException("Streamer.bot download returned an invalid redirect.");
                    Download(new Uri(uri, response.Headers["Location"]), destination, redirects + 1);
                    return;
                }
                if (status != 200 || response.ContentLength > ExpectedBytes)
                    throw new InstallerException("Streamer.bot download returned an invalid response.");
                using (Stream input = response.GetResponseStream())
                using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] buffer = new byte[81920];
                    long total = 0;
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        total += read;
                        if (total > ExpectedBytes) throw new InstallerException("Streamer.bot download exceeds its expected size.");
                        output.Write(buffer, 0, read);
                    }
                    output.Flush(true);
                }
            }
        }

        private static void ValidateUri(Uri uri, int redirects)
        {
            bool official = string.Equals(uri.Host, "streamer.bot", StringComparison.OrdinalIgnoreCase);
            bool storage = uri.Host.EndsWith(".r2.cloudflarestorage.com", StringComparison.OrdinalIgnoreCase);
            if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || uri.Port != 443
                || !string.IsNullOrEmpty(uri.UserInfo) || (redirects == 0 ? !official : !(official || storage)))
                throw new InstallerException("Streamer.bot download URL is not on the official HTTPS allowlist.");
        }
    }
}
