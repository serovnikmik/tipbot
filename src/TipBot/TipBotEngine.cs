using System;
using System.Collections.Generic;
using System.Data.SQLite;
using TipBot.Internal;

namespace TipBot
{
    /// <summary>
    /// Coarse, synchronous API for thin Streamer.bot adapters. All database operations
    /// use short-lived SQLite connections and transactional idempotency.
    /// </summary>
    public sealed partial class TipBotEngine
    {
        private readonly SqliteDatabase _database;
        private readonly TipBotSettings _settings;
        private readonly IClock _clock;
        private readonly TimeZoneInfo _localTimeZone;
        private readonly HashSet<string> _keywords;

        public TipBotEngine(string databasePath, TipBotSettings settings = null,
            IClock clock = null, TimeZoneInfo localTimeZone = null)
        {
            _settings = settings == null
                ? new TipBotSettings()
                : ResultJson.Deserialize<TipBotSettings>(ResultJson.Serialize(settings));
            _settings.Validate();
            _clock = clock ?? SystemClock.Instance;
            _localTimeZone = localTimeZone ?? TimeZoneInfo.Local;
            _keywords = new HashSet<string>(_settings.Keywords, StringComparer.OrdinalIgnoreCase);
            _database = new SqliteDatabase(databasePath, _settings.BusyTimeoutMilliseconds, _clock);
        }

        public ChatResult ProcessChatMessage(ChatMessageRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            string eventId = Guard.Required(request.EventId, "EventId");
            ValidateUserRequest(request.TwitchUserId, request.Login, request.DisplayName);
            DateTimeOffset now = _clock.UtcNow;
            string nowUtc = TimeFormat.Utc(now);
            string localDate = TimeFormat.LocalDate(now, _localTimeZone);
            string chatColor = ChatColorPalette.Normalize(request.ChatColor);

            return _database.Write(connection =>
            {
                ChatResult duplicate;
                if (EventStore.TryGet(connection, SqliteDatabase.ChatEvent, eventId, out duplicate))
                {
                    duplicate.IsDuplicate = true;
                    return duplicate;
                }
                ChatResult result = EnsureCore(connection, request.TwitchUserId, request.Login, request.DisplayName,
                    request.IsLive, localDate, nowUtc, SqliteDatabase.ChatEvent, eventId, chatColor);
                EventStore.Save(connection, SqliteDatabase.ChatEvent, eventId, result, nowUtc);
                return result;
            });
        }

        public ChatResult EnsureUserAndDailyGrant(EnsureUserRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            ValidateUserRequest(request.TwitchUserId, request.Login, request.DisplayName);
            DateTimeOffset now = _clock.UtcNow;
            string nowUtc = TimeFormat.Utc(now);
            string localDate = TimeFormat.LocalDate(now, _localTimeZone);
            string naturalKey = request.TwitchUserId.Trim() + ":" + localDate;
            string chatColor = ChatColorPalette.Normalize(request.ChatColor);

            return _database.Write(connection => EnsureCore(connection, request.TwitchUserId, request.Login,
                request.DisplayName, request.IsLive, localDate, nowUtc, "ensure", naturalKey, chatColor));
        }

        private static void ValidateUserRequest(string twitchUserId, string login, string displayName)
        {
            Guard.TwitchId(twitchUserId);
            Guard.Required(login, "Login");
            Guard.Required(displayName, "DisplayName");
        }

        private ChatResult EnsureCore(SQLiteConnection connection, string id, string login, string displayName,
            bool isLive, string localDate, string nowUtc, string eventType, string eventKey, string chatColor)
        {
            id = id.Trim();
            login = login.Trim();
            displayName = displayName.Trim();
            string normalizedLogin = Guard.NormalizeName(login);
            string normalizedDisplayName = Guard.NormalizeName(displayName);
            AdminSettingsInfo settings = GetAdminSettings(connection);
            UserRecord user = UserStore.FindById(connection, id);

            if (user == null)
            {
                UserStore.Insert(connection, id, login, displayName, normalizedLogin, normalizedDisplayName,
                    settings.InitialFree, settings.InitialPaid, nowUtc, chatColor);
                InsertDailyGrant(connection, id, localDate, "initial", settings.InitialFree, nowUtc);
                EventStore.AddLedger(connection, id, eventType + "-initial", eventKey,
                    settings.InitialFree, settings.InitialPaid, "initial", nowUtc);
                return ChatResult(id, localDate, ChatOutcome.Created,
                    settings.InitialFree, settings.InitialFree, settings.InitialPaid);
            }

            UserStore.UpdateIdentity(connection, id, login, displayName, normalizedLogin, normalizedDisplayName, nowUtc, chatColor);
            if (!isLive) return ChatResult(id, localDate, ChatOutcome.Offline, 0, user.FreeBalance, user.PaidBalance);

            bool alreadyProcessed = SqliteDatabase.Scalar(connection,
                "SELECT 1 FROM daily_grants WHERE twitch_user_id = $user AND local_date = $date;",
                SqliteDatabase.Parameter("$user", id), SqliteDatabase.Parameter("$date", localDate)) != null;
            if (alreadyProcessed)
                return ChatResult(id, localDate, ChatOutcome.AlreadyProcessed, 0, user.FreeBalance, user.PaidBalance);

            int granted = user.FreeBalance >= settings.DailyCap
                ? 0
                : (int)Math.Min(settings.DailyGrant, settings.DailyCap - user.FreeBalance);
            InsertDailyGrant(connection, id, localDate, "daily", granted, nowUtc);
            if (granted > 0)
            {
                user.FreeBalance += granted;
                UserStore.UpdateBalances(connection, id, user.FreeBalance, user.PaidBalance, nowUtc);
                EventStore.AddLedger(connection, id, eventType + "-daily", eventKey, granted, 0, "daily", nowUtc);
            }
            return ChatResult(id, localDate, granted > 0 ? ChatOutcome.DailyGranted : ChatOutcome.DailyCapReached,
                granted, user.FreeBalance, user.PaidBalance);
        }

        private static ChatResult ChatResult(string id, string localDate, ChatOutcome outcome,
            int granted, long free, long paid)
        {
            return new ChatResult
            {
                TwitchUserId = id, LocalDate = localDate, Outcome = outcome,
                FreeGranted = granted, FreeBalance = free, PaidBalance = paid
            };
        }
    }
}
