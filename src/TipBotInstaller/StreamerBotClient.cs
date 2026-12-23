using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace TipBotInstaller
{
    internal sealed class TwitchAccounts
    {
        internal bool BroadcasterConnected { get; set; }
        internal bool BotConnected { get; set; }
        internal string BroadcasterName { get; set; }
        internal string BotName { get; set; }
        internal string BroadcasterId { get; set; }
        internal string BotId { get; set; }
        internal bool UsesSameAccount
        {
            get
            {
                if (!BroadcasterConnected || !BotConnected) return false;
                if (!string.IsNullOrEmpty(BroadcasterId) && !string.IsNullOrEmpty(BotId))
                    return string.Equals(BroadcasterId, BotId, StringComparison.Ordinal);
                return string.Equals(BroadcasterName, BotName, StringComparison.OrdinalIgnoreCase);
            }
        }

        internal static TwitchAccounts Parse(Dictionary<string, object> response)
        {
            TwitchAccounts official = ParseOfficial(response);
            if (official != null) return official;
            var result = new TwitchAccounts();
            Visit(response, "", result);
            return result;
        }

        private static TwitchAccounts ParseOfficial(Dictionary<string, object> response)
        {
            object platformsValue;
            if (!response.TryGetValue("platforms", out platformsValue)) return null;
            Dictionary<string, object> platforms = platformsValue as Dictionary<string, object>;
            if (platforms == null) return null;
            object twitchValue;
            if (!platforms.TryGetValue("twitch", out twitchValue)) return new TwitchAccounts();
            Dictionary<string, object> twitch = twitchValue as Dictionary<string, object>;
            if (twitch == null) return new TwitchAccounts();
            var connected = PlatformNames(response, "connected");
            var disconnected = PlatformNames(response, "disconnected");
            bool online = !disconnected.Contains("twitch") && (connected.Count == 0 || connected.Contains("twitch"));
            var result = new TwitchAccounts
            {
                BroadcasterId = Json.String(twitch, "broadcastUserId"),
                BroadcasterName = Json.String(twitch, "broadcastUser") ?? Json.String(twitch, "broadcastUserName"),
                BotId = Json.String(twitch, "botUserId"),
                BotName = Json.String(twitch, "botUser") ?? Json.String(twitch, "botUserName")
            };
            result.BroadcasterConnected = online && !string.IsNullOrWhiteSpace(result.BroadcasterId)
                && !string.IsNullOrWhiteSpace(result.BroadcasterName);
            result.BotConnected = online && !string.IsNullOrWhiteSpace(result.BotId)
                && !string.IsNullOrWhiteSpace(result.BotName);
            return result;
        }

        private static HashSet<string> PlatformNames(Dictionary<string, object> response, string key)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            object value;
            if (!response.TryGetValue(key, out value) || !(value is IList)) return result;
            foreach (object item in (IList)value)
                if (item is string) result.Add((string)item);
            return result;
        }

        private static void Visit(object value, string path, TwitchAccounts result)
        {
            Dictionary<string, object> obj = value as Dictionary<string, object>;
            if (obj != null)
            {
                string login = Json.String(obj, "login") ?? Json.String(obj, "displayName") ?? Json.String(obj, "name");
                string id = Json.String(obj, "id") ?? Json.String(obj, "userId");
                if (!string.IsNullOrWhiteSpace(login) && !string.IsNullOrWhiteSpace(id))
                {
                    bool connected = true;
                    foreach (string key in new[] { "connected", "isConnected" })
                    {
                        object state;
                        if (obj.TryGetValue(key, out state) && state is bool && !(bool)state) connected = false;
                    }
                    bool bot = path.IndexOf("bot", StringComparison.OrdinalIgnoreCase) >= 0
                        && path.IndexOf("broadcaster", StringComparison.OrdinalIgnoreCase) < 0;
                    object isBot;
                    if (obj.TryGetValue("isBot", out isBot) && isBot is bool && (bool)isBot) bot = true;
                    if (path.IndexOf("twitch", StringComparison.OrdinalIgnoreCase) >= 0 || path.IndexOf("broadcaster", StringComparison.OrdinalIgnoreCase) >= 0 || bot)
                    {
                        if (bot) { result.BotConnected = connected; result.BotName = login; result.BotId = id; }
                        else { result.BroadcasterConnected = connected; result.BroadcasterName = login; result.BroadcasterId = id; }
                    }
                }
                foreach (KeyValuePair<string, object> item in obj) Visit(item.Value, path + "/" + item.Key, result);
                return;
            }
            IList list = value as IList;
            if (list != null) foreach (object item in list) Visit(item, path, result);
        }
    }

    internal sealed class StreamerBotClient : IDisposable
    {
        private readonly WebSocketTransport _transport = new WebSocketTransport();
        private readonly JavaScriptSerializer _serializer = new JavaScriptSerializer();
        private readonly string _password;

        internal StreamerBotClient(string password = "") { _password = password ?? ""; }

        internal async Task ConnectAsync(CancellationToken cancellation)
        {
            await _transport.ConnectAsync(new Uri("ws://127.0.0.1:8080/"), cancellation).ConfigureAwait(false);
            string helloText = await _transport.ReceiveAsync(cancellation).ConfigureAwait(false);
            Dictionary<string, object> hello = Json.ParseObject(helloText);
            object authValue;
            if (hello.TryGetValue("authentication", out authValue) && authValue != null)
            {
                Dictionary<string, object> auth = Json.Object(authValue, "Streamer.bot authentication");
                string proof = ObsAuthentication.Compute(_password, Json.String(auth, "salt"), Json.String(auth, "challenge"));
                await RawRequestAsync("Authenticate", new Dictionary<string, object> { { "authentication", proof } }, cancellation).ConfigureAwait(false);
            }
        }

        internal Task<Dictionary<string, object>> GetBroadcasterAsync(CancellationToken cancellation)
        {
            return RawRequestAsync("GetBroadcaster", null, cancellation);
        }

        internal Task<Dictionary<string, object>> GetActionsAsync(CancellationToken cancellation)
        {
            return RawRequestAsync("GetActions", null, cancellation);
        }

        internal Task<Dictionary<string, object>> DoActionAsync(string name, CancellationToken cancellation)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new InstallerException("Action name is required.");
            return RawRequestAsync("DoAction", new Dictionary<string, object>
            {
                { "action", new Dictionary<string, object> { { "name", name } } },
                { "args", new Dictionary<string, object>() }
            }, cancellation);
        }

        internal Task<Dictionary<string, object>> TestTipAsync(TwitchAccounts accounts, CancellationToken cancellation)
        {
            if (accounts == null || !accounts.BroadcasterConnected || string.IsNullOrWhiteSpace(accounts.BroadcasterId))
                throw new InstallerException("Broadcaster account information is unavailable.");
            string id = "setup-" + Guid.NewGuid().ToString("N");
            return RawRequestAsync("DoAction", new Dictionary<string, object>
            {
                { "action", new Dictionary<string, object> { { "name", "TipBot Tip Command" } } },
                { "args", new Dictionary<string, object>
                {
                    { "msgId", id }, { "message", "!tip" }, { "rawInput", "!tip" },
                    { "userId", accounts.BroadcasterId }, { "userName", accounts.BroadcasterName },
                    { "user", accounts.BroadcasterName }, { "isBroadcaster", true }, { "role", 4 }
                } }
            }, cancellation);
        }

        internal async Task<bool> IsDonationAlertsReadyAsync(CancellationToken cancellation)
        {
            Dictionary<string, object> response = await RawRequestAsync("GetGlobal", new Dictionary<string, object>
            {
                { "variable", "da.donation.reconciliation.baseline.v1" }, { "persisted", true }
            }, cancellation, true).ConfigureAwait(false);
            return IsDonationAlertsReadyResponse(response);
        }

        internal static bool IsDonationAlertsReadyResponse(Dictionary<string, object> response)
        {
            return string.Equals(FindValue(response), "1", StringComparison.Ordinal);
        }

        private async Task<Dictionary<string, object>> RawRequestAsync(string request, Dictionary<string, object> fields,
            CancellationToken cancellation, bool allowError = false)
        {
            var payload = fields == null ? new Dictionary<string, object>() : new Dictionary<string, object>(fields);
            string id = "setup:" + Guid.NewGuid().ToString("N");
            payload["request"] = request;
            payload["id"] = id;
            await _transport.SendAsync(_serializer.Serialize(payload), cancellation).ConfigureAwait(false);
            while (true)
            {
                Dictionary<string, object> response = Json.ParseObject(await _transport.ReceiveAsync(cancellation).ConfigureAwait(false));
                if (!string.Equals(Json.String(response, "id"), id, StringComparison.Ordinal)) continue;
                object status;
                if (!allowError && response.TryGetValue("status", out status) && status is string
                    && !string.Equals((string)status, "ok", StringComparison.OrdinalIgnoreCase))
                    throw new InstallerException("Streamer.bot request failed: " + request);
                return response;
            }
        }

        private static string FindValue(object value)
        {
            Dictionary<string, object> obj = value as Dictionary<string, object>;
            if (obj != null)
            {
                foreach (KeyValuePair<string, object> item in obj)
                    if (item.Key == "value" && item.Value != null) return Convert.ToString(item.Value);
                foreach (KeyValuePair<string, object> item in obj)
                {
                    string found = FindValue(item.Value);
                    if (found != null) return found;
                }
            }
            IList list = value as IList;
            if (list != null) foreach (object item in list)
            {
                string found = FindValue(item);
                if (found != null) return found;
            }
            return null;
        }

        public void Dispose() { _transport.Dispose(); }
    }
}
