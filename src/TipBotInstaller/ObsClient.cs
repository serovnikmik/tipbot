using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace TipBotInstaller
{
    internal static class ObsAuthentication
    {
        internal static string Compute(string password, string salt, string challenge)
        {
            if (string.IsNullOrEmpty(salt) || string.IsNullOrEmpty(challenge)) throw new InstallerException("OBS authentication challenge is missing.");
            string secret = Base64Sha256((password ?? "") + salt);
            return Base64Sha256(secret + challenge);
        }

        private static string Base64Sha256(string value)
        {
            using (SHA256 sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(value)));
        }
    }

    internal sealed class ObsClient : IDisposable
    {
        private readonly WebSocketTransport _transport = new WebSocketTransport(4 * 1024 * 1024);
        private readonly JavaScriptSerializer _serializer = new JavaScriptSerializer();

        internal async Task ConnectAsync(ObsConnectionSettings settings, CancellationToken cancellation)
        {
            await _transport.ConnectAsync(new Uri("ws://" + settings.Host + ":" + settings.Port + "/"), cancellation).ConfigureAwait(false);
            Dictionary<string, object> hello = Json.ParseObject(await _transport.ReceiveAsync(cancellation).ConfigureAwait(false));
            if (ReadOp(hello) != 0) throw new InstallerException("OBS did not send a valid Hello message.");
            Dictionary<string, object> data = Json.RequiredObject(hello, "d");
            var identify = new Dictionary<string, object> { { "rpcVersion", 1 }, { "eventSubscriptions", 0 } };
            object authValue;
            if (data.TryGetValue("authentication", out authValue) && authValue != null)
            {
                Dictionary<string, object> auth = Json.Object(authValue, "OBS authentication");
                identify["authentication"] = ObsAuthentication.Compute(settings.Password,
                    Json.String(auth, "salt"), Json.String(auth, "challenge"));
            }
            await SendAsync(1, identify, cancellation).ConfigureAwait(false);
            Dictionary<string, object> identified = Json.ParseObject(await _transport.ReceiveAsync(cancellation).ConfigureAwait(false));
            if (ReadOp(identified) != 2) throw new InstallerException("OBS authentication or protocol negotiation failed.");
            await RequestAsync("GetVersion", null, cancellation).ConfigureAwait(false);
        }

        internal async Task CreateSourcesAsync(string overlayUrl, string donationUrl, CancellationToken cancellation)
        {
            Dictionary<string, object> scene = await RequestAsync("GetCurrentProgramScene", null, cancellation).ConfigureAwait(false);
            string sceneName = Json.String(scene, "currentProgramSceneName");
            if (string.IsNullOrWhiteSpace(sceneName)) throw new InstallerException("OBS current program scene is unavailable.");
            Dictionary<string, object> items = await RequestAsync("GetSceneItemList", new Dictionary<string, object>
            {
                { "sceneName", sceneName }
            }, cancellation).ConfigureAwait(false);
            var names = new HashSet<string>(StringComparer.Ordinal);
            object itemsValue;
            if (items.TryGetValue("sceneItems", out itemsValue))
                foreach (object value in Json.Array(itemsValue, "sceneItems"))
                {
                    string name = Json.String(Json.Object(value, "scene item"), "sourceName");
                    if (name != null) names.Add(name);
                }
            if (names.Contains("Типы") || (!string.IsNullOrWhiteSpace(donationUrl) && names.Contains("Донат")))
                throw new InstallerException("OBS scene already contains a TipStreamers source with the same name.");
            var created = new List<string>();
            try
            {
                await CreateBrowserAsync(sceneName, "Типы", overlayUrl, 620, 804,
                    () => created.Add("Типы"), cancellation).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(donationUrl))
                    await CreateBrowserAsync(sceneName, "Донат", donationUrl, 1920, 1080,
                        () => created.Add("Донат"), cancellation).ConfigureAwait(false);
            }
            catch
            {
                using (var cleanup = new CancellationTokenSource(10000))
                    foreach (string name in Enumerable.Reverse(created))
                        try
                        {
                            await RequestAsync("RemoveInput", new Dictionary<string, object> { { "inputName", name } }, cleanup.Token);
                        }
                        catch { }
                throw;
            }
        }

        private async Task CreateBrowserAsync(string sceneName, string name, string url, int width, int height,
            Action registered, CancellationToken cancellation)
        {
            await RequestAsync("CreateInput", new Dictionary<string, object>
            {
                { "sceneName", sceneName }, { "inputName", name }, { "inputKind", "browser_source" },
                { "inputSettings", new Dictionary<string, object>
                {
                    { "url", url }, { "width", width }, { "height", height },
                    { "reroute_audio", true }, { "restart_when_active", true }
                } },
                { "sceneItemEnabled", true }
            }, cancellation).ConfigureAwait(false);
            registered();
            await RequestAsync("SetInputAudioMonitorType", new Dictionary<string, object>
            {
                { "inputName", name }, { "monitorType", "OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT" }
            }, cancellation).ConfigureAwait(false);
            await RequestAsync("SetInputMute", new Dictionary<string, object>
            {
                { "inputName", name }, { "inputMuted", false }
            }, cancellation).ConfigureAwait(false);
        }

        private async Task<Dictionary<string, object>> RequestAsync(string type, Dictionary<string, object> data,
            CancellationToken cancellation)
        {
            string id = Guid.NewGuid().ToString("N");
            var request = new Dictionary<string, object>
            {
                { "requestType", type }, { "requestId", id }, { "requestData", data ?? new Dictionary<string, object>() }
            };
            await SendAsync(6, request, cancellation).ConfigureAwait(false);
            while (true)
            {
                Dictionary<string, object> response = Json.ParseObject(await _transport.ReceiveAsync(cancellation).ConfigureAwait(false));
                if (ReadOp(response) != 7) continue;
                Dictionary<string, object> payload = Json.RequiredObject(response, "d");
                if (Json.String(payload, "requestId") != id) continue;
                Dictionary<string, object> status = Json.RequiredObject(payload, "requestStatus");
                object result;
                if (!status.TryGetValue("result", out result) || !(result is bool) || !(bool)result)
                    throw new InstallerException("OBS request failed: " + type);
                object responseData;
                return payload.TryGetValue("responseData", out responseData) && responseData != null
                    ? Json.Object(responseData, "OBS responseData") : new Dictionary<string, object>();
            }
        }

        private Task SendAsync(int op, Dictionary<string, object> data, CancellationToken cancellation)
        {
            return _transport.SendAsync(_serializer.Serialize(new Dictionary<string, object> { { "op", op }, { "d", data } }), cancellation);
        }

        private static int ReadOp(Dictionary<string, object> value) { return Json.Int32(value, "op"); }

        public void Dispose() { _transport.Dispose(); }
    }
}
