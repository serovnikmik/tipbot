using System;
using System.Collections.Generic;
using System.Data.SQLite;
using TipBot.Internal;

namespace TipBot
{
    public sealed partial class TipBotEngine
    {
        public IReadOnlyList<OutboxItem> GetPendingOutbox(int limit = 100)
        {
            ValidateLimit(limit);
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);
            return _database.Read(connection =>
            {
                var ids = new List<long>();
                using (SQLiteCommand command = SqliteDatabase.Command(connection, @"
SELECT outbox_id FROM outbox
WHERE status = 'pending' AND available_utc <= $now ORDER BY outbox_id LIMIT $limit;"))
                {
                    command.Parameters.AddWithValue("$now", nowUtc);
                    command.Parameters.AddWithValue("$limit", limit);
                    using (SQLiteDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read()) ids.Add(reader.GetInt64(0));
                    }
                }
                return ids.ConvertAll(id => ReadOutboxItem(connection, id));
            });
        }

        public OutboxClaimResult ClaimOutbox(OutboxClaimRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            ValidateLimit(request.Limit);
            if (request.LeaseDuration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException("LeaseDuration");
            DateTimeOffset now = _clock.UtcNow;
            DateTimeOffset claimUntil = now.Add(request.LeaseDuration);
            string nowUtc = TimeFormat.Utc(now);
            string claimUntilUtc = TimeFormat.Utc(claimUntil);
            var result = new OutboxClaimResult();

            return _database.Write(connection =>
            {
                var ids = new List<long>();
                using (SQLiteCommand command = SqliteDatabase.Command(connection, @"
SELECT outbox_id FROM outbox
WHERE (status = 'pending' AND available_utc <= $now)
   OR (status = 'claimed' AND claim_until_utc IS NOT NULL AND claim_until_utc <= $now)
ORDER BY outbox_id LIMIT $limit;"))
                {
                    command.Parameters.AddWithValue("$now", nowUtc);
                    command.Parameters.AddWithValue("$limit", request.Limit);
                    using (SQLiteDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read()) ids.Add(reader.GetInt64(0));
                    }
                }

                foreach (long id in ids)
                {
                    Guid token = Guid.NewGuid();
                    SqliteDatabase.Execute(connection, @"
UPDATE outbox SET status = 'claimed', attempts = attempts + 1, claim_token = $token,
                  claim_until_utc = $until, updated_utc = $now
WHERE outbox_id = $id;",
                        SqliteDatabase.Parameter("$token", token.ToString("D")),
                        SqliteDatabase.Parameter("$until", claimUntilUtc), SqliteDatabase.Parameter("$now", nowUtc),
                        SqliteDatabase.Parameter("$id", id));
                    result.Items.Add(ReadOutboxItem(connection, id));
                }
                return result;
            });
        }

        public OutboxOperationResult AckOutbox(long outboxId, Guid claimToken)
        {
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);
            return _database.Write(connection =>
            {
                OutboxItem item = ReadOutboxItem(connection, outboxId);
                OutboxOperationResult precondition = CheckClaim(outboxId, item, claimToken, OutboxOperation.Acknowledge);
                if (precondition != null) return precondition;
                SqliteDatabase.Execute(connection,
                    "UPDATE outbox SET status = 'acknowledged', claim_until_utc = NULL, updated_utc = $now WHERE outbox_id = $id;",
                    SqliteDatabase.Parameter("$now", nowUtc), SqliteDatabase.Parameter("$id", outboxId));
                return OperationResult(outboxId, OutboxOperationStatus.Applied, true);
            });
        }

        public OutboxOperationResult RetryOutbox(long outboxId, Guid claimToken, string error, TimeSpan delay)
        {
            if (delay < TimeSpan.Zero) throw new ArgumentOutOfRangeException("delay");
            DateTimeOffset now = _clock.UtcNow;
            DateTimeOffset available = now.Add(delay);
            string nowUtc = TimeFormat.Utc(now);
            string availableUtc = TimeFormat.Utc(available);
            return _database.Write(connection =>
            {
                OutboxItem item = ReadOutboxItem(connection, outboxId);
                OutboxOperationResult precondition = CheckClaim(outboxId, item, claimToken, OutboxOperation.Retry);
                if (precondition != null) return precondition;
                if (item.Status == OutboxStatus.Pending)
                    return OperationResult(outboxId, OutboxOperationStatus.Applied, true);
                SqliteDatabase.Execute(connection, @"
UPDATE outbox SET status = 'pending', available_utc = $available, claim_until_utc = NULL,
                  last_error = $error, updated_utc = $now WHERE outbox_id = $id;",
                    SqliteDatabase.Parameter("$available", availableUtc), SqliteDatabase.Parameter("$error", error),
                    SqliteDatabase.Parameter("$now", nowUtc), SqliteDatabase.Parameter("$id", outboxId));
                return OperationResult(outboxId, OutboxOperationStatus.Applied, true);
            });
        }
    }
}
