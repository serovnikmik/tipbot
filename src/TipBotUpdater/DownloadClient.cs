using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace TipBotUpdater
{
    internal sealed class DownloadClient
    {
        private const int MaximumRedirects = 5;
        private static readonly HashSet<string> AllowedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "api.github.com", "github.com", "objects.githubusercontent.com",
            "objects-origin.githubusercontent.com", "release-assets.githubusercontent.com",
            "github-releases.githubusercontent.com"
        };

        internal string DownloadString(string url, int maximumBytes, string accept)
        {
            using (MemoryStream output = new MemoryStream())
            {
                Download(url, maximumBytes, accept, output, null);
                return Encoding.UTF8.GetString(output.ToArray());
            }
        }

        internal string DownloadFile(string url, string path, int maximumBytes, string accept)
        {
            using (FileStream output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (SHA256 sha = SHA256.Create())
            {
                Download(url, maximumBytes, accept, output, sha);
                output.Flush(true);
                return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
        }

        private static void Download(string url, int maximumBytes, string accept, Stream output, SHA256 sha)
        {
            Uri uri = ValidateUrl(url);
            for (int redirects = 0; ; redirects++)
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(uri);
                request.Method = "GET";
                request.AllowAutoRedirect = false;
                request.Timeout = 15000;
                request.ReadWriteTimeout = 30000;
                request.UserAgent = "TipBotUpdater/1";
                request.Accept = accept;
                request.Proxy = null;
                HttpWebResponse response;
                try { response = (HttpWebResponse)request.GetResponse(); }
                catch (Exception ex) { throw new UpdateException("GitHub download request failed.", ex); }
                using (response)
                {
                    int status = (int)response.StatusCode;
                    if (status >= 300 && status <= 399)
                    {
                        if (redirects >= MaximumRedirects || string.IsNullOrEmpty(response.Headers["Location"]))
                            throw new UpdateException("GitHub download returned an invalid redirect.");
                        uri = ValidateUrl(new Uri(uri, response.Headers["Location"]).AbsoluteUri);
                        continue;
                    }
                    if (status != 200) throw new UpdateException("GitHub download returned a non-success status.");
                    if (response.ContentLength > maximumBytes) throw new UpdateException("GitHub download exceeds its size limit.");
                    using (Stream input = response.GetResponseStream())
                    {
                        byte[] buffer = new byte[81920];
                        long total = 0;
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            total += read;
                            if (total > maximumBytes) throw new UpdateException("GitHub download exceeds its size limit.");
                            if (sha != null) sha.TransformBlock(buffer, 0, read, null, 0);
                            output.Write(buffer, 0, read);
                        }
                        if (sha != null) sha.TransformFinalBlock(new byte[0], 0, 0);
                    }
                    return;
                }
            }
        }

        private static Uri ValidateUrl(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.Port != 443 || !string.IsNullOrEmpty(uri.UserInfo) || !AllowedHosts.Contains(uri.Host))
                throw new UpdateException("Download URL is not on the fixed HTTPS GitHub allowlist.");
            return uri;
        }
    }

    internal static class ChecksumSidecar
    {
        internal static string Parse(string text, string expectedFileName)
        {
            if (text.EndsWith("\r\n", StringComparison.Ordinal)) text = text.Substring(0, text.Length - 2);
            else if (text.EndsWith("\n", StringComparison.Ordinal)) text = text.Substring(0, text.Length - 1);
            string expectedSuffix = "  " + expectedFileName;
            if (text.Length != 64 + expectedSuffix.Length || !text.EndsWith(expectedSuffix, StringComparison.Ordinal))
                throw new UpdateException("Release ZIP checksum sidecar has an invalid exact format.");
            string digest = text.Substring(0, 64);
            foreach (char c in digest)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                    throw new UpdateException("Release ZIP checksum sidecar has an invalid digest.");
            return digest.ToLowerInvariant();
        }
    }
}
