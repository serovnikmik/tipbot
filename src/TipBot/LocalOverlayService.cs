using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using TipBot.Internal;

namespace TipBot
{
    /// <summary>
    /// Loopback-only overlay server and in-memory view of claimed outbox items.
    /// HttpListener async callbacks use the system thread pool; no worker thread,
    /// process, or timer is created. Browser completion is the only ack boundary.
    /// </summary>
    public sealed class LocalOverlayService : IDisposable
    {
        public const int DefaultPort = 18765;
        public const int MaxActive = 4;
        public const int HoldMilliseconds = 9000;
        private const int MaxAdminNoteBodyBytes = 4000;
        private const int MaxStreamerAvatarBodyBytes = 16 * 1024 * 1024;
        private const int MaxTipSoundBodyBytes = 16 * 1024 * 1024;
        internal const string DefaultUpdaterExePath = @"C:\TipStreamers.bot\updater\TipBotUpdater.exe";

        private readonly object _sync = new object();
        private readonly object _avatarSync = new object();
        private readonly TipBotEngine _engine;
        private readonly string _contentRoot;
        private readonly string _avatarCacheDirectory;
        private readonly string _updaterExePath;
        private readonly StreamerAvatarStore _streamerAvatar;
        private readonly TipSoundStore _tipSound;
        private readonly Func<string, string, string> _avatarResolver;
        private int _tipSoundVolume;
        private readonly int _preferredPort;
        private readonly List<OverlayEntry> _active = new List<OverlayEntry>();
        private readonly Queue<OverlayEntry> _pending = new Queue<OverlayEntry>();
        private readonly Dictionary<long, OverlayEntry> _known = new Dictionary<long, OverlayEntry>();
        private readonly Queue<long> _completedOrder = new Queue<long>();
        private readonly HashSet<string> _avatarSessionAttempts = new HashSet<string>(StringComparer.Ordinal);
        private HttpListener _listener;
        private bool _disposed;

        public LocalOverlayService(TipBotEngine engine, string contentRoot, string avatarCacheDirectory,
            Func<string, string, string> avatarResolver, int preferredPort = DefaultPort,
            string updaterExePath = DefaultUpdaterExePath)
        {
            if (engine == null) throw new ArgumentNullException("engine");
            if (string.IsNullOrWhiteSpace(contentRoot)) throw new ArgumentNullException("contentRoot");
            if (string.IsNullOrWhiteSpace(avatarCacheDirectory)) throw new ArgumentNullException("avatarCacheDirectory");
            if (preferredPort < 0 || preferredPort > 65535 || (preferredPort > 0 && preferredPort < 1024))
                throw new ArgumentOutOfRangeException("preferredPort");
            _engine = engine;
            _contentRoot = Path.GetFullPath(contentRoot);
            _avatarCacheDirectory = Path.GetFullPath(avatarCacheDirectory);
            _updaterExePath = updaterExePath;
            _streamerAvatar = new StreamerAvatarStore(_contentRoot);
            _tipSound = new TipSoundStore(_contentRoot);
            _tipSoundVolume = _engine.GetTipSoundVolume();
            _avatarResolver = avatarResolver;
            _preferredPort = preferredPort;
            Directory.CreateDirectory(_avatarCacheDirectory);
        }

        public string BaseUrl
        {
            get { lock (_sync) return _listener == null ? null : "http://127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture) + "/"; }
        }

        public int Port { get; private set; }
        public bool IsRunning { get { lock (_sync) return _listener != null && _listener.IsListening; } }

        public void Start()
        {
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException("LocalOverlayService");
                if (_listener != null && _listener.IsListening) return;
                int first = _preferredPort == 0 ? DefaultPort : _preferredPort;
                Exception last = null;
                for (int offset = 0; offset < 100 && first + offset <= 65535; offset++)
                {
                    int port = first + offset;
                    var listener = new HttpListener();
                    listener.Prefixes.Add("http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/");
                    try
                    {
                        listener.Start();
                        _listener = listener;
                        Port = port;
                        BeginReceive(listener);
                        return;
                    }
                    catch (HttpListenerException ex)
                    {
                        last = ex;
                        listener.Close();
                    }
                }
                throw new InvalidOperationException("No loopback overlay port was available.", last);
            }
        }

        public void Stop()
        {
            HttpListener listener;
            lock (_sync)
            {
                listener = _listener;
                _listener = null;
                Port = 0;
            }
            if (listener == null) return;
            try { listener.Stop(); } catch (ObjectDisposedException) { }
            try { listener.Close(); } catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
            }
            Stop();
        }

        public bool Enqueue(OutboxItem item, string broadcasterName)
        {
            if (item == null) throw new ArgumentNullException("item");
            if (item.OutboxId <= 0 || !item.ClaimToken.HasValue || item.Status != OutboxStatus.Claimed)
                return false;
            lock (_sync)
            {
                if (_disposed) return false;
                if (_known.ContainsKey(item.OutboxId)) return true;
            }

            string avatarPath = AvatarPath(item.TwitchUserId);
            try
            {
                if (avatarPath != null && _avatarResolver != null)
                {
                    AvatarSessionInfo session = _engine.GetAvatarSession();
                    lock (_avatarSync)
                    {
                        bool cached = File.Exists(avatarPath);
                        bool download = !cached;
                        if (session != null && session.Active && !string.IsNullOrWhiteSpace(session.SessionId))
                        {
                            DateTimeOffset startedUtc;
                            bool validStart = DateTimeOffset.TryParse(session.StartedUtc, CultureInfo.InvariantCulture,
                                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out startedUtc);
                            bool stale = !cached || (validStart && File.GetLastWriteTimeUtc(avatarPath) < startedUtc.UtcDateTime);
                            string attemptKey = session.SessionId + "\n" + item.TwitchUserId;
                            download = stale && _avatarSessionAttempts.Add(attemptKey);
                        }
                        if (download)
                        {
                            string remoteUrl = _avatarResolver(item.TwitchUserId, item.Login);
                            TryDownloadAvatar(remoteUrl, avatarPath);
                        }
                    }
                }
            }
            catch
            {
                // Avatar resolution is deliberately best-effort and never blocks a tip.
            }
            string avatarUrl = AdminAvatarUrl(item.TwitchUserId);

            string displayName;
            string parsedBroadcaster;
            ParsePayload(item.Payload, out displayName, out parsedBroadcaster);
            if (!string.IsNullOrWhiteSpace(broadcasterName)) parsedBroadcaster = broadcasterName.Trim();
            var entry = new OverlayEntry
            {
                Item = item,
                ClaimToken = item.ClaimToken.Value,
                Alert = new OverlayAlert
                {
                    Id = item.OutboxId.ToString(CultureInfo.InvariantCulture),
                    DisplayName = displayName,
                    BroadcasterName = string.IsNullOrWhiteSpace(parsedBroadcaster) ? "RAKIYANA" : parsedBroadcaster,
                    Color = ChatColorPalette.Normalize(item.UserColor)
                        ?? ChatColorPalette.Color(item.PaletteIndex ?? 0),
                    AvatarUrl = avatarUrl
                }
            };
            lock (_sync)
            {
                if (_disposed) return false;
                if (_known.ContainsKey(item.OutboxId)) return true;
                _known.Add(item.OutboxId, entry);
                if (_active.Count < MaxActive) _active.Add(entry);
                else _pending.Enqueue(entry);
                return true;
            }
        }

        public bool Complete(long outboxId)
        {
            OverlayEntry entry;
            lock (_sync)
            {
                if (!_known.TryGetValue(outboxId, out entry)) return false;
                if (entry.Completed) return true;
                if (!_active.Contains(entry) || entry.Completing) return false;
                entry.Completing = true;
            }

            OutboxOperationResult result;
            try { result = _engine.AckOutbox(outboxId, entry.ClaimToken); }
            catch
            {
                lock (_sync) entry.Completing = false;
                throw;
            }
            lock (_sync)
            {
                entry.Completing = false;
                if (result == null || !result.Success) return false;
                entry.Completed = true;
                _completedOrder.Enqueue(outboxId);
                while (_completedOrder.Count > 1024)
                {
                    long expired = _completedOrder.Dequeue();
                    OverlayEntry old;
                    if (_known.TryGetValue(expired, out old) && old.Completed) _known.Remove(expired);
                }
                _active.Remove(entry);
                while (_active.Count < MaxActive && _pending.Count > 0)
                    _active.Add(_pending.Dequeue());
                return true;
            }
        }

        public OverlayQueueSnapshot GetQueueSnapshot()
        {
            lock (_sync)
            {
                var snapshot = new OverlayQueueSnapshot
                {
                    HoldMilliseconds = HoldMilliseconds,
                    StreamerAvatarUrl = _streamerAvatar.Current.Url,
                    TipSoundUrl = _tipSound.Current.Url,
                    TipSoundVolume = _tipSoundVolume
                };
                foreach (OverlayEntry entry in _active) snapshot.Active.Add(Clone(entry.Alert));
                foreach (OverlayEntry entry in _pending) snapshot.Pending.Add(Clone(entry.Alert));
                return snapshot;
            }
        }

        private static OverlayAlert Clone(OverlayAlert alert)
        {
            return new OverlayAlert
            {
                Id = alert.Id,
                DisplayName = alert.DisplayName,
                BroadcasterName = alert.BroadcasterName,
                Color = alert.Color,
                AvatarUrl = alert.AvatarUrl
            };
        }

        private static void ParsePayload(string payload, out string displayName, out string broadcasterName)
        {
            string text = payload ?? "";
            const string separator = " типнул ";
            int split = text.IndexOf(separator, StringComparison.Ordinal);
            displayName = split < 0 ? text : text.Substring(0, split);
            broadcasterName = split < 0 ? null : text.Substring(split + separator.Length);
        }

        private void BeginReceive(HttpListener listener)
        {
            if (!listener.IsListening) return;
            try { listener.BeginGetContext(ReceiveContext, listener); }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private void ReceiveContext(IAsyncResult result)
        {
            var listener = (HttpListener)result.AsyncState;
            HttpListenerContext context;
            try { context = listener.EndGetContext(result); }
            catch (ObjectDisposedException) { return; }
            catch (HttpListenerException) { return; }
            catch (InvalidOperationException) { return; }

            try { ProcessContext(context); }
            catch
            {
                TryStatus(context.Response, 500);
            }
            finally
            {
                try { context.Response.Close(); } catch { }
                lock (_sync)
                {
                    if (ReferenceEquals(_listener, listener) && listener.IsListening) BeginReceive(listener);
                }
            }
        }

        private void ProcessContext(HttpListenerContext context)
        {
            if (!context.Request.IsLocal)
            {
                TryStatus(context.Response, 403);
                return;
            }
            string path = context.Request.Url.AbsolutePath;
            if (string.Equals(path, "/extension/marker", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "GET")) return;
                ServeFile(context.Response, Path.Combine(_contentRoot, "marker", "index.html"),
                    "text/html; charset=utf-8", true);
                return;
            }
            if (string.Equals(path, "/overlay", StringComparison.Ordinal)
                || string.Equals(path, "/overlay/", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "GET")) return;
                ServeFile(context.Response, Path.Combine(_contentRoot, "overlay", "index.html"), "text/html; charset=utf-8", true);
                return;
            }
            if (string.Equals(path, "/queue.json", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "GET")) return;
                WriteText(context.Response, ResultJson.Serialize(GetQueueSnapshot()), "application/json; charset=utf-8", 200, true);
                return;
            }
            if (string.Equals(path, "/complete", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "POST")) return;
                long id;
                if (!long.TryParse(context.Request.QueryString["id"], NumberStyles.None,
                        CultureInfo.InvariantCulture, out id) || id <= 0)
                {
                    WriteText(context.Response, "{\"ok\":false}", "application/json; charset=utf-8", 400, true);
                    return;
                }
                bool completed = Complete(id);
                WriteText(context.Response, completed ? "{\"ok\":true}" : "{\"ok\":false}",
                    "application/json; charset=utf-8", completed ? 200 : 409, true);
                return;
            }
            if (string.Equals(path, "/admin", StringComparison.Ordinal)
                || string.Equals(path, "/admin/", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "GET")) return;
                ServeFile(context.Response, Path.Combine(_contentRoot, "admin", "index.html"), "text/html; charset=utf-8", true);
                return;
            }
            if (string.Equals(path, "/admin/api/snapshot", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "GET")) return;
                WriteAdminJson(context.Response, CreateAdminSnapshot(_engine.GetAdminPanelSnapshot(50)), 200);
                return;
            }
            if (string.Equals(path, "/admin/api/pause", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "POST") || !RequireAdminPost(context)) return;
                string pausedValue = context.Request.QueryString["paused"];
                if (!string.Equals(pausedValue, "0", StringComparison.Ordinal)
                    && !string.Equals(pausedValue, "1", StringComparison.Ordinal))
                {
                    WriteAdminError(context.Response, 400, "paused must be 0 or 1.");
                    return;
                }
                bool paused = pausedValue == "1";
                _engine.SetTipsPaused(paused);
                WriteAdminJson(context.Response, new AdminPauseResponse { Ok = true, Paused = paused }, 200);
                return;
            }
            if (string.Equals(path, "/admin/api/paid", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "POST") || !RequireAdminPost(context)) return;
                ProcessAdminPaid(context);
                return;
            }
            if (string.Equals(path, "/admin/api/daily", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "POST") || !RequireAdminPost(context)) return;
                ProcessAdminDaily(context);
                return;
            }
            if (string.Equals(path, "/admin/api/user/note", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "POST") || !RequireAdminPost(context)) return;
                ProcessAdminUserNote(context);
                return;
            }
            if (string.Equals(path, "/admin/api/user/tip-block", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "POST") || !RequireAdminPost(context)) return;
                ProcessAdminUserTipBlock(context);
                return;
            }
            if (string.Equals(path, "/admin/api/update/status", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "GET")) return;
                WriteAdminJson(context.Response, GetAdminUpdateStatus(), 200);
                return;
            }
            if (string.Equals(path, "/admin/api/update/apply", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "POST") || !RequireAdminPost(context)) return;
                ProcessAdminUpdateApply(context);
                return;
            }
            if (string.Equals(path, "/admin/api/settings", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "POST") || !RequireAdminPost(context)) return;
                ProcessAdminSettings(context);
                return;
            }
            if (string.Equals(path, "/admin/api/commands", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "POST") || !RequireAdminPost(context)) return;
                ProcessAdminCommands(context);
                return;
            }
            if (string.Equals(path, "/admin/api/donation-rate", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "POST") || !RequireAdminPost(context)) return;
                ProcessAdminDonationRate(context);
                return;
            }
            if (string.Equals(path, "/admin/api/donation/test", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "POST") || !RequireAdminPost(context)) return;
                ProcessAdminDonationTest(context);
                return;
            }
            if (string.Equals(path, "/admin/api/avatar", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "POST") || !RequireAdminPost(context)) return;
                ProcessAdminAvatar(context);
                return;
            }
            if (path.StartsWith("/admin/api/streamer-avatar", StringComparison.Ordinal))
            {
                if (!string.Equals(path, "/admin/api/streamer-avatar", StringComparison.Ordinal)
                    || !RequireMethod(context, "POST") || !RequireAdminPost(context)) return;
                ProcessStreamerAvatar(context);
                return;
            }
            if (string.Equals(path, "/admin/api/tip-sound/volume", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "POST") || !RequireAdminPost(context)) return;
                ProcessTipSoundVolume(context);
                return;
            }
            if (string.Equals(path, "/admin/api/tip-sound/reset", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "POST") || !RequireAdminPost(context)) return;
                ProcessTipSoundReset(context);
                return;
            }
            if (string.Equals(path, "/admin/api/tip-sound", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "POST") || !RequireAdminPost(context)) return;
                ProcessTipSoundUpload(context);
                return;
            }
            if (string.Equals(path, "/assets/tip-sound", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "GET")) return;
                TipSoundFile sound = _tipSound.ReadCurrent();
                context.Response.ContentType = sound.ContentType;
                WriteBytes(context.Response, sound.Content, 200, false);
                return;
            }
            if (string.Equals(path, "/assets/streamer-avatar.png", StringComparison.Ordinal)
                || string.Equals(path, "/assets/streamer-avatar-original.png", StringComparison.Ordinal))
            {
                if (!RequireMethod(context, "GET")) return;
                StreamerAvatarFile image = _streamerAvatar.ReadCurrent(path.EndsWith("-original.png", StringComparison.Ordinal));
                context.Response.ContentType = image.ContentType;
                WriteBytes(context.Response, image.Content, 200, false);
                return;
            }
            if (path.StartsWith("/assets/", StringComparison.Ordinal) && TryAssetPath(path, out string relative, out string contentType))
            {
                if (!RequireMethod(context, "GET")) return;
                string fullPath = relative.StartsWith("avatars/", StringComparison.Ordinal)
                    ? Path.Combine(_avatarCacheDirectory, relative.Substring("avatars/".Length))
                    : Path.Combine(_contentRoot, relative.Replace('/', Path.DirectorySeparatorChar));
                ServeFile(context.Response, fullPath, contentType, false);
                return;
            }
            TryStatus(context.Response, 404);
        }

        private bool RequireAdminPost(HttpListenerContext context)
        {
            string port = Port.ToString(CultureInfo.InvariantCulture);
            string expectedHost = "127.0.0.1:" + port;
            string expectedOrigin = "http://" + expectedHost;
            HttpListenerRequest request = context.Request;
            string[] local = request.Headers.GetValues("X-TipBot-Local");
            string[] host = request.Headers.GetValues("Host");
            string[] origin = request.Headers.GetValues("Origin");
            string[] fetchSite = request.Headers.GetValues("Sec-Fetch-Site");
            bool valid = local != null && local.Length == 1
                && string.Equals(local[0], "1", StringComparison.Ordinal)
                && host != null && host.Length == 1
                && string.Equals(host[0], expectedHost, StringComparison.OrdinalIgnoreCase)
                && (origin == null || (origin.Length == 1
                    && string.Equals(origin[0], expectedOrigin, StringComparison.OrdinalIgnoreCase)))
                && (fetchSite == null || (fetchSite.Length == 1
                    && string.Equals(fetchSite[0], "same-origin", StringComparison.OrdinalIgnoreCase)));
            if (valid) return true;
            TryStatus(context.Response, 403);
            return false;
        }

        private void ProcessAdminPaid(HttpListenerContext context)
        {
            string userId = context.Request.QueryString["userId"];
            string deltaValue = context.Request.QueryString["delta"];
            string absoluteValue = context.Request.QueryString["value"];
            string requestId = context.Request.QueryString["requestId"];
            Guid parsedRequestId;
            long parsedValue = 0;
            bool hasDelta = deltaValue != null;
            bool hasValue = absoluteValue != null;
            bool validDelta = string.Equals(deltaValue, "1", StringComparison.Ordinal)
                || string.Equals(deltaValue, "-1", StringComparison.Ordinal);
            bool validValue = hasValue && long.TryParse(absoluteValue, NumberStyles.None, CultureInfo.InvariantCulture, out parsedValue);
            if (!ValidTwitchId(userId) || hasDelta == hasValue || (hasDelta && !validDelta) || (hasValue && !validValue)
                || !Guid.TryParseExact(requestId, "D", out parsedRequestId))
            {
                WriteAdminError(context.Response, 400, "A numeric userId, exactly one delta of 1/-1 or non-negative value, and canonical requestId are required.");
                return;
            }

            AdminPaidAdjustmentResult result = _engine.AdjustPaidBalance(new AdminPaidAdjustmentRequest
            {
                TwitchUserId = userId,
                Delta = hasDelta ? (deltaValue == "1" ? 1 : -1) : 0,
                Value = hasValue ? parsedValue : (long?)null,
                RequestId = parsedRequestId.ToString("D")
            });
            if (result.Outcome == AdminPaidAdjustmentOutcome.UnknownUser)
            {
                WriteAdminError(context.Response, 404, "Unknown Twitch user.");
                return;
            }
            if (result.Outcome == AdminPaidAdjustmentOutcome.NoBalance)
            {
                WriteAdminError(context.Response, 409, "Paid balance is already zero.");
                return;
            }

            AdminPanelSnapshot snapshot = _engine.GetAdminPanelSnapshot(50);
            string login = "";
            string note = "";
            bool tipBlocked = false;
            foreach (AdminUserEntry user in snapshot.Users)
            {
                if (string.Equals(user.TwitchUserId, result.TwitchUserId, StringComparison.Ordinal))
                {
                    login = user.Login;
                    note = user.Note;
                    tipBlocked = user.TipBlocked;
                    break;
                }
            }
            var response = new AdminPaidResponse
            {
                Ok = true,
                Duplicate = result.IsDuplicate,
                User = new AdminUserResponse
                {
                    TwitchUserId = result.TwitchUserId,
                    Login = login,
                    DisplayName = result.TargetDisplayName,
                    FreeBalance = result.FreeBalance.ToString(CultureInfo.InvariantCulture),
                    PaidBalance = result.PaidBalance.ToString(CultureInfo.InvariantCulture),
                    Note = note,
                    TipBlocked = tipBlocked,
                    AvatarUrl = AdminAvatarUrl(result.TwitchUserId)
                }
            };
            WriteAdminJson(context.Response, response, 200);
        }

        private void ProcessAdminDaily(HttpListenerContext context)
        {
            string userId = context.Request.QueryString["userId"];
            string deltaValue = context.Request.QueryString["delta"];
            string absoluteValue = context.Request.QueryString["value"];
            string requestId = context.Request.QueryString["requestId"];
            Guid parsedRequestId;
            long parsedValue = 0;
            bool hasDelta = deltaValue != null;
            bool hasValue = absoluteValue != null;
            bool validDelta = string.Equals(deltaValue, "1", StringComparison.Ordinal)
                || string.Equals(deltaValue, "-1", StringComparison.Ordinal);
            bool validValue = hasValue && long.TryParse(absoluteValue, NumberStyles.None, CultureInfo.InvariantCulture, out parsedValue);
            if (!ValidTwitchId(userId) || hasDelta == hasValue || (hasDelta && !validDelta) || (hasValue && !validValue)
                || !Guid.TryParseExact(requestId, "D", out parsedRequestId))
            {
                WriteAdminError(context.Response, 400, "A numeric userId, exactly one delta of 1/-1 or non-negative value, and canonical requestId are required.");
                return;
            }

            AdminDailyAdjustmentResult result = _engine.AdjustDailyBalance(new AdminDailyAdjustmentRequest
            {
                TwitchUserId = userId,
                Delta = hasDelta ? (deltaValue == "1" ? 1 : -1) : 0,
                Value = hasValue ? parsedValue : (long?)null,
                RequestId = parsedRequestId.ToString("D")
            });
            if (result.Outcome == AdminDailyAdjustmentOutcome.UnknownUser)
            {
                WriteAdminError(context.Response, 404, "Unknown Twitch user.");
                return;
            }
            if (result.Outcome == AdminDailyAdjustmentOutcome.NoBalance)
            {
                WriteAdminError(context.Response, 409, "Daily balance is already zero.");
                return;
            }
            if (result.Outcome == AdminDailyAdjustmentOutcome.CapReached)
            {
                WriteAdminError(context.Response, 409, "Daily balance has reached the current cap.");
                return;
            }

            WriteAdminJson(context.Response, new AdminDailyResponse
            {
                Ok = true,
                Duplicate = result.IsDuplicate,
                User = new AdminUserResponse
                {
                    TwitchUserId = result.TwitchUserId,
                    Login = result.Login,
                    DisplayName = result.TargetDisplayName,
                    FreeBalance = result.FreeBalance.ToString(CultureInfo.InvariantCulture),
                    PaidBalance = result.PaidBalance.ToString(CultureInfo.InvariantCulture),
                    Note = result.Note,
                    TipBlocked = result.TipBlocked,
                    AvatarUrl = AdminAvatarUrl(result.TwitchUserId)
                }
            }, 200);
        }

        private void ProcessAdminUserNote(HttpListenerContext context)
        {
            string userId = context.Request.QueryString["userId"];
            string requestId = context.Request.QueryString["requestId"];
            Guid parsedRequestId;
            string note;
            if (!ValidTwitchId(userId) || !Guid.TryParseExact(requestId, "D", out parsedRequestId)
                || !TryReadAdminNote(context.Request, out note))
            {
                WriteAdminError(context.Response, 400,
                    "A numeric userId, canonical requestId, and strict UTF-8 text/plain note body of at most 4000 bytes are required.");
                return;
            }
            if (note.Length > TipBotEngine.MaxAdminUserNoteLength || note.IndexOf('\0') >= 0)
            {
                WriteAdminError(context.Response, 400, "Admin user note must contain at most 1000 characters and no NUL characters.");
                return;
            }

            AdminUserNoteResult result = _engine.SetAdminUserNote(new AdminUserNoteRequest
            {
                TwitchUserId = userId,
                RequestId = parsedRequestId.ToString("D"),
                Note = note
            });
            if (result.Outcome == AdminUserNoteOutcome.UnknownUser)
            {
                WriteAdminError(context.Response, 404, "Unknown Twitch user.");
                return;
            }

            WriteAdminJson(context.Response, new AdminUserNoteResponse
            {
                Ok = true,
                Duplicate = result.IsDuplicate,
                User = new AdminUserResponse
                {
                    TwitchUserId = result.TwitchUserId,
                    Login = result.Login,
                    DisplayName = result.TargetDisplayName,
                    FreeBalance = result.FreeBalance.ToString(CultureInfo.InvariantCulture),
                    PaidBalance = result.PaidBalance.ToString(CultureInfo.InvariantCulture),
                    Note = result.Note,
                    TipBlocked = result.TipBlocked,
                    AvatarUrl = AdminAvatarUrl(result.TwitchUserId)
                }
            }, 200);
        }

        private void ProcessAdminUserTipBlock(HttpListenerContext context)
        {
            string userId = context.Request.QueryString["userId"];
            string blockedValue = context.Request.QueryString["blocked"];
            string requestId = context.Request.QueryString["requestId"];
            Guid parsedRequestId;
            if (!ValidTwitchId(userId)
                || (!string.Equals(blockedValue, "0", StringComparison.Ordinal)
                    && !string.Equals(blockedValue, "1", StringComparison.Ordinal))
                || !Guid.TryParseExact(requestId, "D", out parsedRequestId))
            {
                WriteAdminError(context.Response, 400,
                    "A numeric userId, blocked value of 0 or 1, and canonical requestId are required.");
                return;
            }

            UserTipBlockResult result = _engine.SetUserTipBlocked(new UserTipBlockRequest
            {
                TwitchUserId = userId,
                Blocked = blockedValue == "1",
                RequestId = parsedRequestId.ToString("D")
            });
            if (result.Outcome == UserTipBlockOutcome.UnknownUser)
            {
                WriteAdminError(context.Response, 404, "Unknown Twitch user.");
                return;
            }

            WriteAdminJson(context.Response, new AdminUserTipBlockResponse
            {
                Ok = true,
                Duplicate = result.IsDuplicate,
                User = new AdminUserResponse
                {
                    TwitchUserId = result.TwitchUserId,
                    Login = result.Login,
                    DisplayName = result.TargetDisplayName,
                    FreeBalance = result.FreeBalance.ToString(CultureInfo.InvariantCulture),
                    PaidBalance = result.PaidBalance.ToString(CultureInfo.InvariantCulture),
                    Note = result.Note,
                    AvatarUrl = AdminAvatarUrl(result.TwitchUserId),
                    TipBlocked = result.TipBlocked
                }
            }, 200);
        }

        private static bool TryReadAdminNote(HttpListenerRequest request, out string note)
        {
            note = null;
            if (!ValidAdminNoteContentType(request.ContentType) || request.ContentLength64 > MaxAdminNoteBodyBytes)
                return false;

            byte[] bytes;
            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[1024];
                while (true)
                {
                    int remaining = MaxAdminNoteBodyBytes + 1 - (int)buffer.Length;
                    if (remaining == 0) return false;
                    int read = request.InputStream.Read(chunk, 0, Math.Min(chunk.Length, remaining));
                    if (read <= 0) break;
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > MaxAdminNoteBodyBytes) return false;
                }
                bytes = buffer.ToArray();
            }

            try { note = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException) { return false; }
            return true;
        }

        private static bool ValidAdminNoteContentType(string contentType)
        {
            if (string.IsNullOrEmpty(contentType)) return false;
            string[] parts = contentType.Split(';');
            if (!string.Equals(parts[0].Trim(), "text/plain", StringComparison.OrdinalIgnoreCase)) return false;
            bool charsetSeen = false;
            for (int i = 1; i < parts.Length; i++)
            {
                string[] parameter = parts[i].Split(new[] { '=' }, 2);
                if (parameter.Length != 2 || charsetSeen
                    || !string.Equals(parameter[0].Trim(), "charset", StringComparison.OrdinalIgnoreCase))
                    return false;
                string charset = parameter[1].Trim().Trim('"');
                if (!string.Equals(charset, "utf-8", StringComparison.OrdinalIgnoreCase)) return false;
                charsetSeen = true;
            }
            return true;
        }

        private AdminUpdateStatusResponse GetAdminUpdateStatus()
        {
            try
            {
                DirectoryInfo appRoot = new DirectoryInfo(_contentRoot).Parent;
                DirectoryInfo installRoot = appRoot == null ? null : appRoot.Parent;
                if (installRoot == null) return EmptyUpdateStatus();

                var logs = new DirectoryInfo(Path.Combine(installRoot.FullName, "logs"));
                if (!logs.Exists) return EmptyUpdateStatus();
                if ((logs.Attributes & FileAttributes.ReparsePoint) != 0) return UnreadableUpdateStatus();

                FileInfo newest = null;
                foreach (FileInfo candidate in logs.EnumerateFiles("TipBotUpdater-*.status.json", SearchOption.TopDirectoryOnly))
                {
                    if (newest == null || candidate.LastWriteTimeUtc > newest.LastWriteTimeUtc) newest = candidate;
                }
                if (newest == null) return EmptyUpdateStatus();

                newest.Refresh();
                if (!newest.Exists || newest.Length > 64 * 1024
                    || (newest.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    return UnreadableUpdateStatus();

                UpdateStatusDocument document;
                using (var stream = new FileStream(newest.FullName, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan))
                {
                    if (stream.Length > 64 * 1024) return UnreadableUpdateStatus();
                    var serializer = new DataContractJsonSerializer(typeof(UpdateStatusDocument));
                    document = (UpdateStatusDocument)serializer.ReadObject(stream);
                }
                if (document == null) return UnreadableUpdateStatus();
                return new AdminUpdateStatusResponse
                {
                    Ok = true,
                    State = SanitizeUpdateStatusText(document.State),
                    ExpectedVersion = SanitizeUpdateStatusText(document.ExpectedVersion),
                    UpdatedUtc = SanitizeUpdateStatusText(document.UpdatedUtc),
                    Detail = SanitizeUpdateStatusText(document.Detail)
                };
            }
            catch
            {
                return UnreadableUpdateStatus();
            }
        }

        private static AdminUpdateStatusResponse EmptyUpdateStatus()
        {
            return new AdminUpdateStatusResponse
            {
                Ok = true,
                State = "none",
                ExpectedVersion = "",
                UpdatedUtc = "",
                Detail = ""
            };
        }

        private static AdminUpdateStatusResponse UnreadableUpdateStatus()
        {
            return new AdminUpdateStatusResponse
            {
                Ok = true,
                State = "error",
                ExpectedVersion = "",
                UpdatedUtc = "",
                Detail = "Update status is unreadable."
            };
        }

        private static string SanitizeUpdateStatusText(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var result = new StringBuilder(Math.Min(value.Length, 256));
            foreach (char c in value)
            {
                if (result.Length == 256) break;
                result.Append(char.IsControl(c) ? ' ' : c);
            }
            return result.ToString().Trim();
        }

        private void ProcessAdminUpdateApply(HttpListenerContext context)
        {
            Version requested;
            if (!TryParseUpdateVersion(context.Request.QueryString["version"], out requested))
            {
                WriteAdminError(context.Response, 400, "A strict three-part numeric version is required.");
                return;
            }
            Version current;
            if (!TryParseUpdateVersion(TipBotVersion.Current, out current))
            {
                WriteAdminError(context.Response, 500, "Current version is unavailable.");
                return;
            }
            if (requested <= current)
            {
                WriteAdminError(context.Response, 409, "The requested version must be newer than the current version.");
                return;
            }

            string canonicalVersion = requested.ToString(3);
            UpdaterLaunchOutcome outcome = UpdaterLauncher.Apply(_updaterExePath, canonicalVersion);
            if (outcome == UpdaterLaunchOutcome.AlreadyRunning)
            {
                WriteAdminError(context.Response, 409, "An update is already being applied.");
                return;
            }
            if (outcome == UpdaterLaunchOutcome.MissingUpdater)
            {
                WriteAdminError(context.Response, 404, "Updater is not installed.");
                return;
            }
            if (outcome != UpdaterLaunchOutcome.Started)
            {
                WriteAdminError(context.Response, 500, "Updater could not be started.");
                return;
            }
            WriteAdminJson(context.Response, new AdminUpdateApplyResponse
            {
                Ok = true,
                Version = canonicalVersion
            }, 200);
        }

        private static bool TryParseUpdateVersion(string value, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(value)) return false;
            string[] parts = value.Split('.');
            if (parts.Length != 3) return false;
            var components = new int[3];
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length == 0) return false;
                foreach (char c in parts[i]) if (c < '0' || c > '9') return false;
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out components[i]))
                    return false;
            }
            version = new Version(components[0], components[1], components[2]);
            return string.Equals(value, version.ToString(3), StringComparison.Ordinal);
        }

        private void ProcessAdminSettings(HttpListenerContext context)
        {
            Guid requestId;
            int paidTipsPerUnit;
            int donationUnitRub;
            int dailyCap;
            int initialFree;
            int initialPaid;
            int? dailyGrant;
            if (!Guid.TryParseExact(context.Request.QueryString["requestId"], "D", out requestId)
                || !TryStrictSetting(context.Request.QueryString["paidTipsPerUnit"], 1, out paidTipsPerUnit)
                || !TryStrictSetting(context.Request.QueryString["donationUnitRub"], 1, out donationUnitRub)
                || !TryStrictSetting(context.Request.QueryString["dailyCap"], 1, out dailyCap)
                || !TryStrictSetting(context.Request.QueryString["initialFree"], 0, out initialFree)
                || !TryStrictSetting(context.Request.QueryString["initialPaid"], 0, out initialPaid)
                || !TryOptionalStrictSetting(context.Request.QueryString["dailyGrant"], 0, out dailyGrant)
                || initialFree > dailyCap)
            {
                WriteAdminError(context.Response, 400,
                    "A canonical requestId, positive Int32 pricing and dailyCap, nonnegative Int32 initial balances and optional dailyGrant, and initialFree <= dailyCap are required.");
                return;
            }

            AdminSettingsResult result;
            try
            {
                result = _engine.SetAdminSettings(new AdminSettingsRequest
                {
                    RequestId = requestId.ToString("D"),
                    PaidTipsPerUnit = paidTipsPerUnit,
                    DonationUnitRub = donationUnitRub,
                    DailyCap = dailyCap,
                    InitialFree = initialFree,
                    InitialPaid = initialPaid,
                    DailyGrant = dailyGrant
                });
            }
            catch (OverflowException)
            {
                WriteAdminError(context.Response, 409, "Paid balance overflow during daily cap conversion.");
                return;
            }
            WriteAdminJson(context.Response, CreateAdminSettingsResponse(result), 200);
        }

        private static bool TryStrictSetting(string value, int minimum, out int parsed)
        {
            return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed) && parsed >= minimum;
        }

        private static bool TryOptionalStrictSetting(string value, int minimum, out int? parsed)
        {
            parsed = null;
            if (value == null) return true;
            int parsedValue;
            if (!TryStrictSetting(value, minimum, out parsedValue)) return false;
            parsed = parsedValue;
            return true;
        }

        private AdminSettingsResponse CreateAdminSettingsResponse(AdminSettingsResult result)
        {
            var response = new AdminSettingsResponse
            {
                Ok = result.Ok,
                Duplicate = result.IsDuplicate,
                PaidTipsPerUnit = result.PaidTipsPerUnit,
                DonationUnitRub = result.DonationUnitRub,
                DailyCap = result.DailyCap,
                InitialFree = result.InitialFree,
                InitialPaid = result.InitialPaid,
                DailyGrant = result.DailyGrant
            };
            foreach (AdminUserEntry user in result.Users)
            {
                response.Users.Add(new AdminUserResponse
                {
                    TwitchUserId = user.TwitchUserId,
                    Login = user.Login,
                    DisplayName = user.DisplayName,
                    FreeBalance = user.FreeBalance.ToString(CultureInfo.InvariantCulture),
                    PaidBalance = user.PaidBalance.ToString(CultureInfo.InvariantCulture),
                    Note = user.Note,
                    TipBlocked = user.TipBlocked,
                    AvatarUrl = AdminAvatarUrl(user.TwitchUserId)
                });
            }
            return response;
        }

        private void ProcessAdminCommands(HttpListenerContext context)
        {
            string requestId = context.Request.QueryString["requestId"];
            Guid parsedRequestId;
            if (!Guid.TryParseExact(requestId, "D", out parsedRequestId)
                || context.Request.ContentLength64 > 128 * 1024
                || !string.Equals((context.Request.ContentType ?? "").Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
            {
                WriteAdminError(context.Response, 400, "Canonical requestId and a JSON command profile are required.");
                return;
            }
            try
            {
                using (var reader = new StreamReader(context.Request.InputStream, new UTF8Encoding(false, true)))
                {
                    string json = reader.ReadToEnd();
                    var request = new ChatCommandProfileRequest
                    {
                        RequestId = parsedRequestId.ToString("D"),
                        Profile = ResultJson.Deserialize<ChatCommandProfile>(json)
                    };
                    ChatCommandProfileResult result = _engine.SetChatCommandProfile(request);
                    WriteAdminJson(context.Response, result, 200);
                }
            }
            catch (Exception)
            {
                WriteAdminError(context.Response, 400, "Command profile is invalid; the previous profile was preserved.");
            }
        }

        private void ProcessAdminDonationRate(HttpListenerContext context)
        {
            int paidTipsPerUnit;
            int donationUnitRub;
            if (!int.TryParse(context.Request.QueryString["paidTipsPerUnit"], NumberStyles.None,
                    CultureInfo.InvariantCulture, out paidTipsPerUnit) || paidTipsPerUnit <= 0
                || !int.TryParse(context.Request.QueryString["donationUnitRub"], NumberStyles.None,
                    CultureInfo.InvariantCulture, out donationUnitRub) || donationUnitRub <= 0)
            {
                WriteAdminError(context.Response, 400, "Positive integer paidTipsPerUnit and donationUnitRub are required.");
                return;
            }
            _engine.SetDonationPricing(paidTipsPerUnit, donationUnitRub);
            WriteAdminJson(context.Response, new AdminDonationRateResponse
            {
                Ok = true,
                PaidTipsPerUnit = paidTipsPerUnit,
                DonationUnitRub = donationUnitRub
            }, 200);
        }

        private void ProcessAdminDonationTest(HttpListenerContext context)
        {
            string donationId = context.Request.QueryString["id"];
            donationId = donationId == null ? null : donationId.Trim();
            if (string.IsNullOrWhiteSpace(donationId) || donationId.Length > 200)
            {
                WriteAdminError(context.Response, 400, "A nonempty donation id of at most 200 characters is required.");
                return;
            }
            if (!_engine.MarkDonationTest(donationId))
            {
                WriteAdminError(context.Response, 404, "Unknown donation.");
                return;
            }
            WriteAdminJson(context.Response, new AdminDonationTestResponse { Ok = true, IsTest = true }, 200);
        }

        private void ProcessStreamerAvatar(HttpListenerContext context)
        {
            string requestId = context.Request.QueryString["requestId"];
            Guid parsedRequestId;
            int x, y, width, height;
            if (!Guid.TryParseExact(requestId, "D", out parsedRequestId)
                || !int.TryParse(context.Request.QueryString["x"], NumberStyles.Integer, CultureInfo.InvariantCulture, out x)
                || !int.TryParse(context.Request.QueryString["y"], NumberStyles.Integer, CultureInfo.InvariantCulture, out y)
                || !int.TryParse(context.Request.QueryString["width"], NumberStyles.Integer, CultureInfo.InvariantCulture, out width)
                || !int.TryParse(context.Request.QueryString["height"], NumberStyles.Integer, CultureInfo.InvariantCulture, out height))
            {
                WriteAdminError(context.Response, 400, "Canonical requestId and integer crop bounds are required.");
                return;
            }

            string contentType = context.Request.ContentType == null ? "" : context.Request.ContentType.Split(';')[0].Trim().ToLowerInvariant();
            bool replacement = contentType == "image/png" || contentType == "image/jpeg";
            bool recrop = contentType.Length == 0 || contentType == "application/x-www-form-urlencoded";
            if (!replacement && !recrop)
            {
                WriteAdminError(context.Response, 400, "PNG, JPEG, or an empty recrop body is required.");
                return;
            }
            if (context.Request.ContentLength64 > MaxStreamerAvatarBodyBytes)
            {
                WriteAdminError(context.Response, 400, "Avatar image exceeds the 16 MiB limit.");
                return;
            }

            byte[] body;
            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[16384];
                while (true)
                {
                    int remaining = MaxStreamerAvatarBodyBytes + 1 - (int)buffer.Length;
                    if (remaining == 0)
                    {
                        WriteAdminError(context.Response, 400, "Avatar image exceeds the 16 MiB limit.");
                        return;
                    }
                    int read = context.Request.InputStream.Read(chunk, 0, Math.Min(chunk.Length, remaining));
                    if (read <= 0) break;
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > MaxStreamerAvatarBodyBytes)
                    {
                        WriteAdminError(context.Response, 400, "Avatar image exceeds the 16 MiB limit.");
                        return;
                    }
                }
                body = buffer.ToArray();
            }
            if ((replacement && body.Length == 0) || (recrop && body.Length != 0))
            {
                WriteAdminError(context.Response, 400, "A replacement requires image bytes; recrop requires an empty body.");
                return;
            }

            try
            {
                string previousVersion = _streamerAvatar.Current.Version;
                StreamerAvatarInfo avatar = _streamerAvatar.Save(parsedRequestId.ToString("D"),
                    replacement ? contentType : null, replacement ? body : null, x, y, width, height);
                WriteAdminJson(context.Response, new StreamerAvatarMutationResponse
                {
                    Ok = true,
                    Duplicate = string.Equals(previousVersion, avatar.Version, StringComparison.Ordinal),
                    Avatar = StreamerAvatarDetails(avatar)
                }, 200);
            }
            catch (ArgumentException)
            {
                WriteAdminError(context.Response, 400, "Avatar image or crop is invalid.");
            }
            catch (Exception)
            {
                WriteAdminError(context.Response, 500, "Avatar could not be saved; the previous avatar was preserved.");
            }
        }

        private void ProcessTipSoundVolume(HttpListenerContext context)
        {
            string requestId = context.Request.QueryString["requestId"];
            Guid parsedRequestId;
            int volume;
            if (!Guid.TryParseExact(requestId, "D", out parsedRequestId)
                || !int.TryParse(context.Request.QueryString["volume"], NumberStyles.None,
                    CultureInfo.InvariantCulture, out volume) || volume < 0 || volume > 100)
            {
                WriteAdminError(context.Response, 400, "Canonical requestId and volume from 0 to 100 are required.");
                return;
            }
            try
            {
                TipSoundVolumeResult result = _engine.SetTipSoundVolume(parsedRequestId.ToString("D"), volume);
                _tipSoundVolume = result.Volume;
                WriteAdminJson(context.Response, new TipSoundVolumeResponse
                {
                    Ok = true,
                    Duplicate = result.IsDuplicate,
                    Volume = result.Volume
                }, 200);
            }
            catch (Exception)
            {
                WriteAdminError(context.Response, 500, "Tip sound volume could not be saved.");
            }
        }

        private void ProcessTipSoundReset(HttpListenerContext context)
        {
            string requestId = context.Request.QueryString["requestId"];
            Guid parsedRequestId;
            if (!Guid.TryParseExact(requestId, "D", out parsedRequestId))
            {
                WriteAdminError(context.Response, 400, "Canonical requestId is required.");
                return;
            }
            try
            {
                string previousVersion = _tipSound.Current.Version;
                TipSoundVolumeResult volumeResult = _engine.SetTipSoundVolume(parsedRequestId.ToString("D"), 50);
                _tipSoundVolume = volumeResult.Volume;
                TipSoundInfo sound = _tipSound.Reset(parsedRequestId.ToString("D"));
                WriteAdminJson(context.Response, new TipSoundMutationResponse
                {
                    Ok = true,
                    Duplicate = previousVersion == null,
                    Sound = TipSoundDetails(sound, _tipSoundVolume)
                }, 200);
            }
            catch (Exception)
            {
                WriteAdminError(context.Response, 500, "Default tip sound could not be restored.");
            }
        }

        private void ProcessTipSoundUpload(HttpListenerContext context)
        {
            string requestId = context.Request.QueryString["requestId"];
            Guid parsedRequestId;
            string format = context.Request.QueryString["format"];
            string name = context.Request.QueryString["name"];
            if (!Guid.TryParseExact(requestId, "D", out parsedRequestId)
                || !string.Equals(format, "mp3", StringComparison.Ordinal)
                    && !string.Equals(format, "wav", StringComparison.Ordinal)
                    && !string.Equals(format, "ogg", StringComparison.Ordinal)
                || context.Request.ContentLength64 <= 0 || context.Request.ContentLength64 > MaxTipSoundBodyBytes)
            {
                WriteAdminError(context.Response, 400, "Canonical requestId and an MP3/WAV/OGG body up to 16 MiB are required.");
                return;
            }

            byte[] body;
            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[16384];
                while (true)
                {
                    int remaining = MaxTipSoundBodyBytes + 1 - (int)buffer.Length;
                    if (remaining == 0)
                    {
                        WriteAdminError(context.Response, 400, "Tip sound exceeds the 16 MiB limit.");
                        return;
                    }
                    int read = context.Request.InputStream.Read(chunk, 0, Math.Min(chunk.Length, remaining));
                    if (read <= 0) break;
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > MaxTipSoundBodyBytes)
                    {
                        WriteAdminError(context.Response, 400, "Tip sound exceeds the 16 MiB limit.");
                        return;
                    }
                }
                body = buffer.ToArray();
            }

            try
            {
                string previousVersion = _tipSound.Current.Version;
                TipSoundInfo sound = _tipSound.Save(parsedRequestId.ToString("D"), format, name, body);
                WriteAdminJson(context.Response, new TipSoundMutationResponse
                {
                    Ok = true,
                    Duplicate = string.Equals(previousVersion, sound.Version, StringComparison.Ordinal),
                    Sound = TipSoundDetails(sound, _tipSoundVolume)
                }, 200);
            }
            catch (ArgumentException)
            {
                WriteAdminError(context.Response, 400, "Tip sound file or signature is invalid; the previous sound was preserved.");
            }
            catch (Exception)
            {
                WriteAdminError(context.Response, 500, "Tip sound could not be saved; the previous sound was preserved.");
            }
        }

        private static TipSoundDetails TipSoundDetails(TipSoundInfo sound, int volume)
        {
            return new TipSoundDetails
            {
                Version = sound.Version,
                Name = sound.Name,
                Url = sound.Url,
                Format = sound.Format,
                Size = sound.Size,
                Volume = volume
            };
        }

        private static StreamerAvatarDetails StreamerAvatarDetails(StreamerAvatarInfo avatar)
        {
            return new StreamerAvatarDetails
            {
                Version = avatar.Version,
                Url = avatar.Url,
                OriginalUrl = avatar.OriginalUrl,
                OriginalWidth = avatar.OriginalWidth,
                OriginalHeight = avatar.OriginalHeight,
                CropX = avatar.CropX,
                CropY = avatar.CropY,
                CropWidth = avatar.CropWidth,
                CropHeight = avatar.CropHeight
            };
        }

        private void ProcessAdminAvatar(HttpListenerContext context)
        {
            string userId = context.Request.QueryString["userId"];
            if (!ValidTwitchId(userId))
            {
                WriteAdminError(context.Response, 400, "A numeric userId is required.");
                return;
            }

            AdminPanelSnapshot snapshot = _engine.GetAdminPanelSnapshot(50);
            AdminUserEntry existing = null;
            foreach (AdminUserEntry user in snapshot.Users)
            {
                if (string.Equals(user.TwitchUserId, userId, StringComparison.Ordinal))
                {
                    existing = user;
                    break;
                }
            }
            if (existing == null)
            {
                WriteAdminError(context.Response, 404, "Unknown Twitch user.");
                return;
            }

            bool updated = false;
            lock (_avatarSync)
            {
                try
                {
                    string remoteUrl = _avatarResolver == null ? null : _avatarResolver(existing.TwitchUserId, existing.Login);
                    updated = TryDownloadAvatar(remoteUrl, AvatarPath(existing.TwitchUserId));
                }
                catch
                {
                    // A refresh must not discard a previously cached avatar or its fallback.
                }
            }
            if (!updated)
            {
                WriteAdminError(context.Response, 502, "Avatar upstream refresh failed.");
                return;
            }
            WriteAdminJson(context.Response, new AdminAvatarResponse
            {
                Ok = true,
                AvatarUrl = AdminAvatarUrl(existing.TwitchUserId)
            }, 200);
        }

        private AdminSnapshotResponse CreateAdminSnapshot(AdminPanelSnapshot snapshot)
        {
            var response = new AdminSnapshotResponse
            {
                Paused = snapshot.Paused,
                DonationPaidTotal = snapshot.DonationPaidTotal,
                DonationRevenueRub = snapshot.DonationRevenueRub,
                PaidTipsPerUnit = snapshot.PaidTipsPerUnit,
                DonationUnitRub = snapshot.DonationUnitRub,
                DailyCap = snapshot.DailyCap,
                InitialFree = snapshot.InitialFree,
                InitialPaid = snapshot.InitialPaid,
                Version = snapshot.Version,
                DailyGrant = snapshot.DailyGrant,
                StreamerAvatar = StreamerAvatarDetails(_streamerAvatar.Current),
                CommandProfile = _engine.GetChatCommandProfile(),
                TipSound = TipSoundDetails(_tipSound.Current, _tipSoundVolume)
            };
            foreach (AdminUserEntry user in snapshot.Users)
            {
                response.Users.Add(new AdminUserResponse
                {
                    TwitchUserId = user.TwitchUserId,
                    Login = user.Login,
                    DisplayName = user.DisplayName,
                    FreeBalance = user.FreeBalance.ToString(CultureInfo.InvariantCulture),
                    PaidBalance = user.PaidBalance.ToString(CultureInfo.InvariantCulture),
                    Note = user.Note,
                    TipBlocked = user.TipBlocked,
                    AvatarUrl = AdminAvatarUrl(user.TwitchUserId)
                });
            }
            foreach (AdminRecentTip tip in snapshot.RecentTips)
            {
                response.Recent.Add(new AdminRecentResponse
                {
                    DisplayName = tip.DisplayName,
                    CreatedUtc = tip.CreatedUtc,
                    Status = tip.OutboxStatus
                });
            }
            foreach (AdminDonationEntry donation in snapshot.Donations)
            {
                response.Donations.Add(new AdminDonationResponse
                {
                    DonationId = donation.DonationId,
                    DonorName = donation.DonorName,
                    AmountRub = donation.AmountRub,
                    CreatedUtc = donation.CreatedUtc,
                    Outcome = donation.Outcome,
                    CreditedPaid = donation.CreditedPaid,
                    IsTest = donation.IsTest
                });
            }
            return response;
        }

        private string AdminAvatarUrl(string twitchUserId)
        {
            const string fallback = "/assets/twitch-profile-icon.png";
            try
            {
                string path = AvatarPath(twitchUserId);
                if (path != null && File.Exists(path))
                {
                    long version = File.GetLastWriteTimeUtc(path).Ticks;
                    return "/assets/avatars/" + twitchUserId + ".png?v="
                        + version.ToString(CultureInfo.InvariantCulture);
                }
            }
            catch
            {
                // Avatar metadata is best-effort, just like avatar resolution for alerts.
            }
            return fallback;
        }

        private static void WriteAdminJson<T>(HttpListenerResponse response, T value, int status)
        {
            WriteText(response, ResultJson.Serialize(value), "application/json; charset=utf-8", status, true);
        }

        private static void WriteAdminError(HttpListenerResponse response, int status, string message)
        {
            WriteAdminJson(response, new AdminErrorResponse { Error = message }, status);
        }

        private bool TryAssetPath(string path, out string relative, out string contentType)
        {
            relative = null;
            contentType = null;
            const string avatarPrefix = "/assets/avatars/";
            if (path.StartsWith(avatarPrefix, StringComparison.Ordinal))
            {
                string name = path.Substring(avatarPrefix.Length);
                if (!name.EndsWith(".png", StringComparison.Ordinal)) return false;
                string id = name.Substring(0, name.Length - 4);
                if (!ValidTwitchId(id)) return false;
                relative = "avatars/" + name;
                contentType = "image/png";
                return true;
            }

            switch (path)
            {
                case "/assets/tip-frame.png":
                case "/assets/tip-frame-empty.png":
                case "/assets/tip-button-inactive-112x50.png":
                    relative = path.Substring(1);
                    contentType = "image/png";
                    return true;
                case "/assets/rakiyana_avatar_icon.png":
                case "/assets/twitch-profile-icon.png":
                case "/assets/twitch-moderator-badge.png":
                    relative = path.Substring(1);
                    contentType = "image/png";
                    return true;
                case "/assets/Ui_coins.mp3":
                    relative = "assets/Ui_coins.mp3";
                    contentType = "audio/mpeg";
                    return true;
                case "/assets/fonts/radiance-light.otf":
                    relative = "assets/fonts/radiance-light.otf";
                    contentType = "font/otf";
                    return true;
                default:
                    return false;
            }
        }

        private static bool RequireMethod(HttpListenerContext context, string method)
        {
            if (string.Equals(context.Request.HttpMethod, method, StringComparison.Ordinal)) return true;
            context.Response.Headers["Allow"] = method;
            TryStatus(context.Response, 405);
            return false;
        }

        private static void ServeFile(HttpListenerResponse response, string path, string contentType, bool noStore)
        {
            if (!File.Exists(path))
            {
                TryStatus(response, 404);
                return;
            }
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 3 && bytes[0] == 0xff && bytes[1] == 0xd8) contentType = "image/jpeg";
            else if (bytes.Length >= 3 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46) contentType = "image/gif";
            response.ContentType = contentType;
            WriteBytes(response, bytes, 200, noStore);
        }

        private static void WriteText(HttpListenerResponse response, string text, string contentType, int status, bool noStore)
        {
            response.ContentType = contentType;
            WriteBytes(response, Encoding.UTF8.GetBytes(text), status, noStore);
        }

        private static void WriteBytes(HttpListenerResponse response, byte[] bytes, int status, bool noStore)
        {
            response.StatusCode = status;
            response.ContentLength64 = bytes.LongLength;
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Cache-Control"] = noStore ? "no-store" : "public, max-age=3600";
            response.OutputStream.Write(bytes, 0, bytes.Length);
        }

        private static void TryStatus(HttpListenerResponse response, int status)
        {
            try
            {
                response.StatusCode = status;
                response.ContentLength64 = 0;
                response.Headers["X-Content-Type-Options"] = "nosniff";
            }
            catch { }
        }

        private string AvatarPath(string twitchUserId)
        {
            return ValidTwitchId(twitchUserId)
                ? Path.Combine(_avatarCacheDirectory, twitchUserId + ".png")
                : null;
        }

        private static bool ValidTwitchId(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 32) return false;
            foreach (char c in value) if (c < '0' || c > '9') return false;
            return true;
        }

        private static bool TryDownloadAvatar(string remoteUrl, string destination)
        {
            Uri uri;
            if (destination == null || string.IsNullOrWhiteSpace(remoteUrl)
                || !Uri.TryCreate(remoteUrl, UriKind.Absolute, out uri)
                || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;

            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.Method = "GET";
            request.Timeout = 3000;
            request.ReadWriteTimeout = 3000;
            request.AllowAutoRedirect = true;
            request.UserAgent = "TipBot-Local-Overlay/2.0";
            using (var response = (HttpWebResponse)request.GetResponse())
            using (Stream input = response.GetResponseStream())
            {
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > 5 * 1024 * 1024
                    || !string.Equals(response.ResponseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
                using (var buffer = new MemoryStream())
                {
                    var chunk = new byte[16384];
                    int read;
                    while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
                    {
                        buffer.Write(chunk, 0, read);
                        if (buffer.Length > 5 * 1024 * 1024) return false;
                    }
                    byte[] bytes = buffer.ToArray();
                    if (!LooksLikeImage(bytes)) return false;
                    string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllBytes(temporary, bytes);
                        if (File.Exists(destination)) File.Replace(temporary, destination, null);
                        else File.Move(temporary, destination);
                        return true;
                    }
                    finally
                    {
                        if (File.Exists(temporary)) File.Delete(temporary);
                    }
                }
            }
        }

        private static bool LooksLikeImage(byte[] bytes)
        {
            if (bytes.Length < 10) return false;
            bool png = bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4e && bytes[3] == 0x47;
            bool jpeg = bytes[0] == 0xff && bytes[1] == 0xd8;
            bool gif = bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46;
            return png || jpeg || gif;
        }

        [DataContract]
        private sealed class UpdateStatusDocument
        {
            [DataMember(Name = "state", IsRequired = true)]
            internal string State { get; set; }
            [DataMember(Name = "expectedVersion", IsRequired = true)]
            internal string ExpectedVersion { get; set; }
            [DataMember(Name = "updatedUtc", IsRequired = true)]
            internal string UpdatedUtc { get; set; }
            [DataMember(Name = "detail", IsRequired = true)]
            internal string Detail { get; set; }
        }

        private sealed class OverlayEntry
        {
            internal OutboxItem Item;
            internal Guid ClaimToken;
            internal OverlayAlert Alert;
            internal bool Completing;
            internal bool Completed;
        }
    }

    [DataContract]
    public sealed class OverlayQueueSnapshot
    {
        public OverlayQueueSnapshot()
        {
            Active = new List<OverlayAlert>();
            Pending = new List<OverlayAlert>();
        }

        [DataMember(Name = "active", Order = 1)]
        public List<OverlayAlert> Active { get; private set; }
        [DataMember(Name = "pending", Order = 2)]
        public List<OverlayAlert> Pending { get; private set; }
        [DataMember(Name = "holdMilliseconds", Order = 3)]
        public int HoldMilliseconds { get; set; }
        [DataMember(Name = "streamerAvatarUrl", Order = 4)]
        public string StreamerAvatarUrl { get; set; }
        [DataMember(Name = "tipSoundUrl", Order = 5)]
        public string TipSoundUrl { get; set; }
        [DataMember(Name = "tipSoundVolume", Order = 6)]
        public int TipSoundVolume { get; set; }
    }

    [DataContract]
    public sealed class OverlayAlert
    {
        [DataMember(Name = "id", Order = 1)]
        public string Id { get; set; }
        [DataMember(Name = "displayName", Order = 2)]
        public string DisplayName { get; set; }
        [DataMember(Name = "broadcasterName", Order = 3)]
        public string BroadcasterName { get; set; }
        [DataMember(Name = "color", Order = 4)]
        public string Color { get; set; }
        [DataMember(Name = "avatarUrl", Order = 5)]
        public string AvatarUrl { get; set; }
    }

    [DataContract]
    public sealed class AdminSnapshotResponse
    {
        public AdminSnapshotResponse()
        {
            Users = new List<AdminUserResponse>();
            Recent = new List<AdminRecentResponse>();
            Donations = new List<AdminDonationResponse>();
        }

        [DataMember(Name = "paused", Order = 1)]
        public bool Paused { get; set; }
        [DataMember(Name = "users", Order = 2)]
        public List<AdminUserResponse> Users { get; private set; }
        [DataMember(Name = "recent", Order = 3)]
        public List<AdminRecentResponse> Recent { get; private set; }
        [DataMember(Name = "donations", Order = 4)]
        public List<AdminDonationResponse> Donations { get; private set; }
        [DataMember(Name = "donationPaidTotal", Order = 5)]
        public string DonationPaidTotal { get; set; }
        [DataMember(Name = "donationRevenueRub", Order = 6)]
        public string DonationRevenueRub { get; set; }
        [DataMember(Name = "paidTipsPerUnit", Order = 7)]
        public int PaidTipsPerUnit { get; set; }
        [DataMember(Name = "donationUnitRub", Order = 8)]
        public int DonationUnitRub { get; set; }
        [DataMember(Name = "dailyCap", Order = 9)]
        public int DailyCap { get; set; }
        [DataMember(Name = "initialFree", Order = 10)]
        public int InitialFree { get; set; }
        [DataMember(Name = "initialPaid", Order = 11)]
        public int InitialPaid { get; set; }
        [DataMember(Name = "version", Order = 12)]
        public string Version { get; set; }
        [DataMember(Name = "dailyGrant", Order = 13)]
        public int DailyGrant { get; set; }
        [DataMember(Name = "streamerAvatar", Order = 14)]
        public StreamerAvatarDetails StreamerAvatar { get; set; }
        [DataMember(Name = "commandProfile", Order = 15)]
        public ChatCommandProfile CommandProfile { get; set; }
        [DataMember(Name = "tipSound", Order = 16)]
        public TipSoundDetails TipSound { get; set; }
    }

    [DataContract]
    public sealed class StreamerAvatarDetails
    {
        [DataMember(Name = "version", Order = 1)] public string Version { get; set; }
        [DataMember(Name = "url", Order = 2)] public string Url { get; set; }
        [DataMember(Name = "originalUrl", Order = 3)] public string OriginalUrl { get; set; }
        [DataMember(Name = "originalWidth", Order = 4)] public int OriginalWidth { get; set; }
        [DataMember(Name = "originalHeight", Order = 5)] public int OriginalHeight { get; set; }
        [DataMember(Name = "cropX", Order = 6)] public int CropX { get; set; }
        [DataMember(Name = "cropY", Order = 7)] public int CropY { get; set; }
        [DataMember(Name = "cropWidth", Order = 8)] public int CropWidth { get; set; }
        [DataMember(Name = "cropHeight", Order = 9)] public int CropHeight { get; set; }
    }

    [DataContract]
    public sealed class TipSoundDetails
    {
        [DataMember(Name = "version", Order = 1)] public string Version { get; set; }
        [DataMember(Name = "name", Order = 2)] public string Name { get; set; }
        [DataMember(Name = "url", Order = 3)] public string Url { get; set; }
        [DataMember(Name = "format", Order = 4)] public string Format { get; set; }
        [DataMember(Name = "size", Order = 5)] public long Size { get; set; }
        [DataMember(Name = "volume", Order = 6)] public int Volume { get; set; }
    }

    [DataContract]
    public sealed class TipSoundMutationResponse
    {
        [DataMember(Name = "ok", Order = 1)] public bool Ok { get; set; }
        [DataMember(Name = "duplicate", Order = 2)] public bool Duplicate { get; set; }
        [DataMember(Name = "sound", Order = 3)] public TipSoundDetails Sound { get; set; }
    }

    [DataContract]
    public sealed class TipSoundVolumeResponse
    {
        [DataMember(Name = "ok", Order = 1)] public bool Ok { get; set; }
        [DataMember(Name = "duplicate", Order = 2)] public bool Duplicate { get; set; }
        [DataMember(Name = "volume", Order = 3)] public int Volume { get; set; }
    }

    [DataContract]
    public sealed class StreamerAvatarMutationResponse
    {
        [DataMember(Name = "ok", Order = 1)] public bool Ok { get; set; }
        [DataMember(Name = "duplicate", Order = 2)] public bool Duplicate { get; set; }
        [DataMember(Name = "avatar", Order = 3)] public StreamerAvatarDetails Avatar { get; set; }
    }

    [DataContract]
    public sealed class AdminSettingsResponse
    {
        public AdminSettingsResponse()
        {
            Users = new List<AdminUserResponse>();
        }

        [DataMember(Name = "ok", Order = 1)]
        public bool Ok { get; set; }
        [DataMember(Name = "duplicate", Order = 2)]
        public bool Duplicate { get; set; }
        [DataMember(Name = "paidTipsPerUnit", Order = 3)]
        public int PaidTipsPerUnit { get; set; }
        [DataMember(Name = "donationUnitRub", Order = 4)]
        public int DonationUnitRub { get; set; }
        [DataMember(Name = "dailyCap", Order = 5)]
        public int DailyCap { get; set; }
        [DataMember(Name = "initialFree", Order = 6)]
        public int InitialFree { get; set; }
        [DataMember(Name = "initialPaid", Order = 7)]
        public int InitialPaid { get; set; }
        [DataMember(Name = "users", Order = 8)]
        public List<AdminUserResponse> Users { get; private set; }
        [DataMember(Name = "dailyGrant", Order = 9)]
        public int DailyGrant { get; set; }
    }

    [DataContract]
    public sealed class AdminUserResponse
    {
        [DataMember(Name = "twitchUserId", Order = 1)]
        public string TwitchUserId { get; set; }
        [DataMember(Name = "login", Order = 2)]
        public string Login { get; set; }
        [DataMember(Name = "displayName", Order = 3)]
        public string DisplayName { get; set; }
        [DataMember(Name = "freeBalance", Order = 4)]
        public string FreeBalance { get; set; }
        [DataMember(Name = "paidBalance", Order = 5)]
        public string PaidBalance { get; set; }
        [DataMember(Name = "note", Order = 6)]
        public string Note { get; set; }
        [DataMember(Name = "avatarUrl", Order = 7)]
        public string AvatarUrl { get; set; }
        [DataMember(Name = "tipBlocked", Order = 8)]
        public bool TipBlocked { get; set; }
    }

    [DataContract]
    public sealed class AdminRecentResponse
    {
        [DataMember(Name = "displayName", Order = 1)]
        public string DisplayName { get; set; }
        [DataMember(Name = "createdUtc", Order = 2)]
        public string CreatedUtc { get; set; }
        [DataMember(Name = "status", Order = 3)]
        public string Status { get; set; }
    }

    [DataContract]
    public sealed class AdminDonationResponse
    {
        [DataMember(Name = "donationId", Order = 1)]
        public string DonationId { get; set; }
        [DataMember(Name = "donorName", Order = 2)]
        public string DonorName { get; set; }
        [DataMember(Name = "amountRub", Order = 3)]
        public string AmountRub { get; set; }
        [DataMember(Name = "createdUtc", Order = 4)]
        public string CreatedUtc { get; set; }
        [DataMember(Name = "outcome", Order = 5)]
        public string Outcome { get; set; }
        [DataMember(Name = "creditedPaid", Order = 6)]
        public string CreditedPaid { get; set; }
        [DataMember(Name = "isTest", Order = 7)]
        public bool IsTest { get; set; }
    }

    [DataContract]
    public sealed class AdminUpdateApplyResponse
    {
        [DataMember(Name = "ok", Order = 1)]
        public bool Ok { get; set; }
        [DataMember(Name = "version", Order = 2)]
        public string Version { get; set; }
    }

    [DataContract]
    public sealed class AdminUpdateStatusResponse
    {
        [DataMember(Name = "ok", Order = 1)]
        public bool Ok { get; set; }
        [DataMember(Name = "state", Order = 2)]
        public string State { get; set; }
        [DataMember(Name = "expectedVersion", Order = 3)]
        public string ExpectedVersion { get; set; }
        [DataMember(Name = "updatedUtc", Order = 4)]
        public string UpdatedUtc { get; set; }
        [DataMember(Name = "detail", Order = 5)]
        public string Detail { get; set; }
    }

    [DataContract]
    public sealed class AdminDonationRateResponse
    {
        [DataMember(Name = "ok", Order = 1)]
        public bool Ok { get; set; }
        [DataMember(Name = "paidTipsPerUnit", Order = 2)]
        public int PaidTipsPerUnit { get; set; }
        [DataMember(Name = "donationUnitRub", Order = 3)]
        public int DonationUnitRub { get; set; }
    }

    [DataContract]
    public sealed class AdminDonationTestResponse
    {
        [DataMember(Name = "ok", Order = 1)]
        public bool Ok { get; set; }
        [DataMember(Name = "isTest", Order = 2)]
        public bool IsTest { get; set; }
    }

    [DataContract]
    public sealed class AdminPauseResponse
    {
        [DataMember(Name = "ok", Order = 1)]
        public bool Ok { get; set; }
        [DataMember(Name = "paused", Order = 2)]
        public bool Paused { get; set; }
    }

    [DataContract]
    public sealed class AdminPaidResponse
    {
        [DataMember(Name = "ok", Order = 1)]
        public bool Ok { get; set; }
        [DataMember(Name = "duplicate", Order = 2)]
        public bool Duplicate { get; set; }
        [DataMember(Name = "user", Order = 3)]
        public AdminUserResponse User { get; set; }
    }

    [DataContract]
    public sealed class AdminDailyResponse
    {
        [DataMember(Name = "ok", Order = 1)]
        public bool Ok { get; set; }
        [DataMember(Name = "duplicate", Order = 2)]
        public bool Duplicate { get; set; }
        [DataMember(Name = "user", Order = 3)]
        public AdminUserResponse User { get; set; }
    }

    [DataContract]
    public sealed class AdminUserNoteResponse
    {
        [DataMember(Name = "ok", Order = 1)]
        public bool Ok { get; set; }
        [DataMember(Name = "duplicate", Order = 2)]
        public bool Duplicate { get; set; }
        [DataMember(Name = "user", Order = 3)]
        public AdminUserResponse User { get; set; }
    }

    [DataContract]
    public sealed class AdminUserTipBlockResponse
    {
        [DataMember(Name = "ok", Order = 1)]
        public bool Ok { get; set; }
        [DataMember(Name = "duplicate", Order = 2)]
        public bool Duplicate { get; set; }
        [DataMember(Name = "user", Order = 3)]
        public AdminUserResponse User { get; set; }
    }

    [DataContract]
    public sealed class AdminAvatarResponse
    {
        [DataMember(Name = "ok", Order = 1)]
        public bool Ok { get; set; }
        [DataMember(Name = "avatarUrl", Order = 2)]
        public string AvatarUrl { get; set; }
    }

    [DataContract]
    public sealed class AdminErrorResponse
    {
        [DataMember(Name = "error", Order = 1)]
        public string Error { get; set; }
    }
}
