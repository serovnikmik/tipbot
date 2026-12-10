using System;
using System.Data.SQLite;
using System.Globalization;
using TipBot.Internal;

namespace TipBot
{
    public sealed class AvatarSessionInfo
    {
        public string SessionId { get; set; }
        public string StartedUtc { get; set; }
        public bool Active { get; set; }
    }

    public sealed partial class TipBotEngine
    {
        private const string AvatarSessionIdKey = "avatar_session_id";
        private const string AvatarSessionStartedKey = "avatar_session_started_utc";
        private const string AvatarSessionActiveKey = "avatar_session_active";

        public AvatarSessionInfo GetAvatarSession()
        {
            return _database.Read(connection =>
            {
                AvatarSessionInfo session = ReadAvatarSession(connection);
                return session.Active && !string.IsNullOrWhiteSpace(session.SessionId)
                    ? session
                    : new AvatarSessionInfo();
            });
        }

        public AvatarSessionInfo StartAvatarSession()
        {
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);
            return _database.Write(connection =>
            {
                AvatarSessionInfo existing = ReadAvatarSession(connection);
                if (existing.Active && !string.IsNullOrWhiteSpace(existing.SessionId)) return existing;

                var started = new AvatarSessionInfo
                {
                    SessionId = Guid.NewGuid().ToString("D"),
                    StartedUtc = nowUtc,
                    Active = true
                };
                SetAvatarState(connection, AvatarSessionIdKey, started.SessionId, nowUtc);
                SetAvatarState(connection, AvatarSessionStartedKey, started.StartedUtc, nowUtc);
                SetAvatarState(connection, AvatarSessionActiveKey, "1", nowUtc);
                return started;
            });
        }

        public void EndAvatarSession()
        {
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);
            _database.Write(connection =>
            {
                SetAvatarState(connection, AvatarSessionActiveKey, "0", nowUtc);
                return true;
            });
        }

        private static AvatarSessionInfo ReadAvatarSession(SQLiteConnection connection)
        {
            return new AvatarSessionInfo
            {
                SessionId = AvatarStateValue(connection, AvatarSessionIdKey),
                StartedUtc = AvatarStateValue(connection, AvatarSessionStartedKey),
                Active = string.Equals(AvatarStateValue(connection, AvatarSessionActiveKey), "1", StringComparison.Ordinal)
            };
        }

        private static string AvatarStateValue(SQLiteConnection connection, string key)
        {
            object value = SqliteDatabase.Scalar(connection,
                "SELECT value FROM app_state WHERE key = $key;", SqliteDatabase.Parameter("$key", key));
            return value == null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private static void SetAvatarState(SQLiteConnection connection, string key, string value, string nowUtc)
        {
            SqliteDatabase.Execute(connection, @"
INSERT INTO app_state(key, value, updated_utc) VALUES ($key, $value, $now)
ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_utc = excluded.updated_utc;",
                SqliteDatabase.Parameter("$key", key), SqliteDatabase.Parameter("$value", value),
                SqliteDatabase.Parameter("$now", nowUtc));
        }
    }
}
