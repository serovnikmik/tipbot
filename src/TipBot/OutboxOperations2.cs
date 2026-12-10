using System;
using System.Data.SQLite;
using TipBot.Internal;

namespace TipBot
{
    public sealed partial class TipBotEngine
    {
        private enum OutboxOperation
        {
            Acknowledge,
            Retry,
            DeadLetter
        }

        public OutboxOperationResult DeadLetterOutbox(long outboxId, Guid claimToken, string error)
        {
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);
            return _database.Write(connection =>
            {
                OutboxItem item = ReadOutboxItem(connection, outboxId);
                OutboxOperationResult precondition = CheckClaim(outboxId, item, claimToken, OutboxOperation.DeadLetter);
                if (precondition != null) return precondition;
                if (item.Status == OutboxStatus.DeadLettered)
                    return OperationResult(outboxId, OutboxOperationStatus.AlreadyDeadLettered, true);
                SqliteDatabase.Execute(connection, @"
UPDATE outbox SET status = 'dead', claim_until_utc = NULL, last_error = $error, updated_utc = $now
WHERE outbox_id = $id;",
                    SqliteDatabase.Parameter("$error", error), SqliteDatabase.Parameter("$now", nowUtc),
                    SqliteDatabase.Parameter("$id", outboxId));
                return OperationResult(outboxId, OutboxOperationStatus.Applied, true);
            });
        }

        private static OutboxOperationResult CheckClaim(long outboxId, OutboxItem item, Guid token, OutboxOperation operation)
        {
            if (item == null) return OperationResult(outboxId, OutboxOperationStatus.NotFound, false);
            if (!item.ClaimToken.HasValue || item.ClaimToken.Value != token)
                return OperationResult(item.OutboxId, OutboxOperationStatus.ClaimMismatch, false);
            if (item.Status == OutboxStatus.Acknowledged)
                return OperationResult(item.OutboxId, OutboxOperationStatus.AlreadyAcknowledged,
                    operation == OutboxOperation.Acknowledge);
            if (item.Status == OutboxStatus.DeadLettered)
                return OperationResult(item.OutboxId, OutboxOperationStatus.AlreadyDeadLettered,
                    operation == OutboxOperation.DeadLetter);
            if (item.Status == OutboxStatus.Pending && operation == OutboxOperation.Acknowledge)
                return OperationResult(item.OutboxId, OutboxOperationStatus.ClaimMismatch, false);
            return null;
        }

        private static OutboxOperationResult OperationResult(long id, OutboxOperationStatus status, bool success)
        {
            return new OutboxOperationResult { OutboxId = id, Status = status, Success = success };
        }

        private static void ValidateLimit(int limit)
        {
            if (limit < 1 || limit > 1000) throw new ArgumentOutOfRangeException("limit", "Limit must be between 1 and 1000.");
        }

        private static OutboxItem ReadOutboxItem(SQLiteConnection connection, long id)
        {
            using (SQLiteCommand command = SqliteDatabase.Command(connection, @"
SELECT o.outbox_id, o.source_event_key, o.kind, o.payload, o.status, o.attempts, o.available_utc,
       o.claim_token, o.claim_until_utc, o.last_error, o.created_utc,
       o.twitch_user_id, o.user_color, o.palette_index, u.login
FROM outbox o LEFT JOIN users u ON u.twitch_user_id = o.twitch_user_id
WHERE o.outbox_id = $id;"))
            {
                command.Parameters.AddWithValue("$id", id);
                using (SQLiteDataReader reader = command.ExecuteReader())
                {
                    if (!reader.Read()) return null;
                    return new OutboxItem
                    {
                        OutboxId = reader.GetInt64(0),
                        EventKey = reader.GetString(1),
                        Kind = reader.GetString(2),
                        Payload = reader.GetString(3),
                        Status = ParseOutboxStatus(reader.GetString(4)),
                        Attempts = reader.GetInt32(5),
                        AvailableUtc = TimeFormat.ParseUtc(reader.GetString(6)),
                        ClaimToken = reader.IsDBNull(7) ? (Guid?)null : Guid.Parse(reader.GetString(7)),
                        ClaimUntilUtc = reader.IsDBNull(8) ? (DateTimeOffset?)null : TimeFormat.ParseUtc(reader.GetString(8)),
                        LastError = reader.IsDBNull(9) ? null : reader.GetString(9),
                        CreatedUtc = TimeFormat.ParseUtc(reader.GetString(10)),
                        TwitchUserId = reader.IsDBNull(11) ? null : reader.GetString(11),
                        UserColor = reader.IsDBNull(12) ? null : reader.GetString(12),
                        PaletteIndex = reader.IsDBNull(13) ? (int?)null : reader.GetInt32(13),
                        Login = reader.IsDBNull(14) ? null : reader.GetString(14)
                    };
                }
            }
        }

        private static OutboxStatus ParseOutboxStatus(string value)
        {
            switch (value)
            {
                case "pending": return OutboxStatus.Pending;
                case "claimed": return OutboxStatus.Claimed;
                case "acknowledged": return OutboxStatus.Acknowledged;
                case "dead": return OutboxStatus.DeadLettered;
                default: throw new InvalidOperationException("Unknown outbox status: " + value);
            }
        }
    }
}
