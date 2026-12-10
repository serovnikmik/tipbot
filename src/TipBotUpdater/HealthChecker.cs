using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace TipBotUpdater
{
    internal static class HealthChecker
    {
        private const string BaseUrl = "http://127.0.0.1:18765";

        internal static void WaitUntilHealthy(string expectedVersion)
        {
            Stopwatch timeout = Stopwatch.StartNew();
            while (timeout.ElapsedMilliseconds < UpdateSettings.HealthTimeoutMilliseconds)
            {
                try
                {
                    CheckOnce(expectedVersion);
                    return;
                }
                catch { }
                Thread.Sleep(2000);
            }
            throw new UpdateException("Updated host did not pass bounded snapshot, overlay, and queue health checks.");
        }

        internal static void CheckOnce(string expectedVersion)
        {
            string snapshotText = Get(BaseUrl + "/admin/api/snapshot");
            Dictionary<string, object> snapshot = JsonUtility.ReadObject(snapshotText, "Admin snapshot");
            string version = JsonUtility.GetRequiredString(snapshot, "version", "Admin snapshot");
            if (!string.Equals(version, expectedVersion, StringComparison.Ordinal))
                throw new UpdateException("Admin snapshot version does not match.");
            string overlay = Get(BaseUrl + "/overlay");
            if (overlay.IndexOf("<html", StringComparison.OrdinalIgnoreCase) < 0)
                throw new UpdateException("Overlay health response is not HTML.");
            Dictionary<string, object> queue = JsonUtility.ReadObject(Get(BaseUrl + "/queue.json"), "Overlay queue");
            if (!queue.ContainsKey("active") || !queue.ContainsKey("pending") || !queue.ContainsKey("holdMilliseconds"))
                throw new UpdateException("Overlay queue health response is incomplete.");
        }

        private static string Get(string url)
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.Timeout = 3000;
            request.ReadWriteTimeout = 3000;
            request.Proxy = null;
            using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
            {
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > 2 * 1024 * 1024)
                    throw new UpdateException("Health endpoint returned an invalid response.");
                using (Stream input = response.GetResponseStream())
                using (MemoryStream output = new MemoryStream())
                {
                    byte[] buffer = new byte[16384];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (output.Length > 2 * 1024 * 1024 - read) throw new UpdateException("Health response is too large.");
                        output.Write(buffer, 0, read);
                    }
                    if (output.Length == 0) throw new UpdateException("Health response is empty.");
                    return Encoding.UTF8.GetString(output.ToArray());
                }
            }
        }
    }
}
