using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TipBotInstaller
{
    internal static class HealthChecker
    {
        internal static async Task<string> GetInstalledVersionAsync(CancellationToken cancellation)
        {
            Dictionary<string, object> snapshot = await GetSnapshotAsync(cancellation).ConfigureAwait(false);
            string version = Json.String(snapshot, "version");
            if (string.IsNullOrWhiteSpace(version)) throw new InstallerException("TipBot admin response has no version.");
            return version;
        }

        internal static async Task<Dictionary<string, object>> GetSnapshotAsync(CancellationToken cancellation)
        {
            string json = await GetAsync("http://127.0.0.1:18765/admin/api/snapshot", cancellation).ConfigureAwait(false);
            return Json.ParseObject(json);
        }

        internal static async Task CheckOverlayAsync(CancellationToken cancellation)
        {
            string json = await GetAsync("http://127.0.0.1:18765/queue.json", cancellation).ConfigureAwait(false);
            Dictionary<string, object> queue = Json.ParseObject(json);
            if (queue.Count == 0) throw new InstallerException("TipBot overlay queue response is empty.");
        }

        private static Task<string> GetAsync(string url, CancellationToken cancellation)
        {
            var completion = new TaskCompletionSource<string>();
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.Timeout = 5000;
            request.ReadWriteTimeout = 5000;
            request.Proxy = null;
            request.Accept = "application/json";
            CancellationTokenRegistration registration = cancellation.Register(() => completion.TrySetCanceled());
            request.BeginGetResponse(asyncResult =>
            {
                try
                {
                    using (var response = (HttpWebResponse)request.EndGetResponse(asyncResult))
                    using (Stream input = response.GetResponseStream())
                    using (var output = new MemoryStream())
                    {
                        byte[] buffer = new byte[8192];
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (output.Length > 2 * 1024 * 1024 - read) throw new InstallerException("TipBot health response is too large.");
                            output.Write(buffer, 0, read);
                        }
                        completion.TrySetResult(Encoding.UTF8.GetString(output.ToArray()));
                    }
                }
                catch (Exception ex) { completion.TrySetException(new InstallerException("TipBot local health check failed.", ex)); }
                finally { registration.Dispose(); }
            }, null);
            return completion.Task;
        }
    }
}
