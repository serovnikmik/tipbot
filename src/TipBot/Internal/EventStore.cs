using System.Data.SQLite;

namespace TipBot.Internal
{
    internal static class EventStore
    {
        internal static bool TryGet<T>(SQLiteConnection connection, string eventType, string eventKey, out T result)
        {
            object json = SqliteDatabase.Scalar(connection,
                "SELECT result_json FROM processed_events WHERE event_type = $type AND event_key = $key;",
                SqliteDatabase.Parameter("$type", eventType), SqliteDatabase.Parameter("$key", eventKey));
            if (json == null)
            {
                result = default(T);
                return false;
            }
            result = ResultJson.Deserialize<T>((string)json);
            return true;
        }

        internal static void Save<T>(SQLiteConnection connection, string eventType, string eventKey, T result, string nowUtc)
        {
            SqliteDatabase.Execute(connection, @"
INSERT INTO processed_events(event_type, event_key, result_json, processed_utc)
VALUES ($type, $key, $json, $now);",
                SqliteDatabase.Parameter("$type", eventType), SqliteDatabase.Parameter("$key", eventKey),
                SqliteDatabase.Parameter("$json", ResultJson.Serialize(result)), SqliteDatabase.Parameter("$now", nowUtc));
        }

        internal static void AddLedger(SQLiteConnection connection, string userId, string eventType, string eventKey,
            long freeDelta, long paidDelta, string reason, string nowUtc)
        {
            SqliteDatabase.Execute(connection, @"
INSERT INTO ledger(twitch_user_id, event_type, event_key, free_delta, paid_delta, reason, created_utc)
VALUES ($user, $type, $key, $free, $paid, $reason, $now);",
                SqliteDatabase.Parameter("$user", userId), SqliteDatabase.Parameter("$type", eventType),
                SqliteDatabase.Parameter("$key", eventKey), SqliteDatabase.Parameter("$free", freeDelta),
                SqliteDatabase.Parameter("$paid", paidDelta), SqliteDatabase.Parameter("$reason", reason),
                SqliteDatabase.Parameter("$now", nowUtc));
        }
    }
}
