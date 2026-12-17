using System;
using System.Collections.Generic;
using System.Data.SQLite;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class SchemaV7Tests : TestBase
    {
        private void Execute(string sql)
        {
            var builder = new SQLiteConnectionStringBuilder { DataSource = DatabasePath, Version = 3, Pooling = false, ForeignKeys = true };
            using (var connection = new SQLiteConnection(builder.ToString()))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                command.ExecuteNonQuery();
            }
        }

        private Dictionary<string, string> TableDefinitionsExceptDailyGrants()
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var builder = new SQLiteConnectionStringBuilder { DataSource = DatabasePath, Version = 3, Pooling = false, ForeignKeys = true };
            using (var connection = new SQLiteConnection(builder.ToString()))
            using (var command = new SQLiteCommand(@"SELECT name, sql FROM sqlite_master
WHERE type = 'table' AND name NOT LIKE 'sqlite_%'
  AND name NOT IN ('daily_grants', 'daily_grants_v6', 'daily_grants_v7') ORDER BY name;", connection))
            {
                connection.Open();
                using (SQLiteDataReader reader = command.ExecuteReader())
                    while (reader.Read()) result.Add(reader.GetString(0), reader.GetString(1));
            }
            return result;
        }

        [Test]
        public void MigrationSixToSevenRebuildsOnlyDailyGrantsAndPreservesEverything()
        {
            Chat("100");
            Chat("200");
            Donate("schema7-donation", 100);
            Tip("schema7-tip", "100");
            Engine.SetDonationPricing(7, 70);
            Engine.SetAdminUserNote(new AdminUserNoteRequest { RequestId = "schema7-note", TwitchUserId = "200", Note = "preserved note" });
            Engine.SetUserTipBlocked(new UserTipBlockRequest { RequestId = "schema7-block", TwitchUserId = "200", Blocked = true });
            Execute(@"
UPDATE users SET free_balance = 2, paid_balance = 17 WHERE twitch_user_id = '100';
UPDATE users SET free_balance = 1, paid_balance = 23 WHERE twitch_user_id = '200';
UPDATE daily_grants SET created_utc = '2025-12-31T23:59:59.1234567Z' WHERE twitch_user_id = '200';
CREATE TABLE daily_grants_v6 (
    twitch_user_id TEXT NOT NULL REFERENCES users(twitch_user_id) ON DELETE CASCADE,
    local_date TEXT NOT NULL,
    grant_type TEXT NOT NULL CHECK (grant_type IN ('initial', 'daily')),
    free_granted INTEGER NOT NULL CHECK (free_granted BETWEEN 0 AND 3),
    created_utc TEXT NOT NULL,
    PRIMARY KEY (twitch_user_id, local_date)
);
INSERT INTO daily_grants_v6 SELECT * FROM daily_grants;
DROP TABLE daily_grants;
ALTER TABLE daily_grants_v6 RENAME TO daily_grants;
DROP INDEX ix_ledger_user_event_id;
DELETE FROM schema_migrations WHERE version IN (7, 8);
PRAGMA user_version = 6;");
            Dictionary<string, string> beforeDefinitions = TableDefinitionsExceptDailyGrants();
            AdminPanelSnapshot before = Engine.GetAdminPanelSnapshot(0);
            long users = Count("users");
            long ledger = Count("ledger");
            long outbox = Count("outbox");
            long donations = Count("donations");
            long processed = Count("processed_events");

            Engine = CreateEngine();
            Engine = CreateEngine();

            Assert.AreEqual(8, Convert.ToInt32(Scalar("PRAGMA user_version;")));
            Assert.AreEqual(8, Count("schema_migrations"));
            Assert.AreEqual("ok", Scalar("PRAGMA integrity_check;"));
            Assert.IsNull(Scalar("PRAGMA foreign_key_check;"));
            CollectionAssert.AreEqual(beforeDefinitions, TableDefinitionsExceptDailyGrants());
            StringAssert.Contains("free_granted BETWEEN 0 AND 2147483647",
                Convert.ToString(Scalar("SELECT sql FROM sqlite_master WHERE name = 'daily_grants';")));
            Assert.AreEqual(users, Count("users"));
            Assert.AreEqual(ledger, Count("ledger"));
            Assert.AreEqual(outbox, Count("outbox"));
            Assert.AreEqual(donations, Count("donations"));
            Assert.AreEqual(processed, Count("processed_events"));
            Assert.AreEqual(2, Count("daily_grants"));
            Assert.AreEqual("2025-12-31T23:59:59.1234567Z", Scalar("SELECT created_utc FROM daily_grants WHERE twitch_user_id = '200';"));
            Assert.AreEqual(2, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(17, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(1, Engine.GetBalances("200").FreeBalance);
            Assert.AreEqual(23, Engine.GetBalances("200").PaidBalance);
            Assert.AreEqual(7, Engine.GetDonationPricing().PaidTipsPerUnit);
            Assert.AreEqual(70, Engine.GetDonationPricing().DonationUnitRub);
            AdminPanelSnapshot after = Engine.GetAdminPanelSnapshot(0);
            Assert.AreEqual(before.DonationPaidTotal, after.DonationPaidTotal);
            Assert.AreEqual(before.DonationRevenueRub, after.DonationRevenueRub);
            Assert.AreEqual("preserved note", after.Users.Find(user => user.TwitchUserId == "200").Note);
            Assert.IsTrue(after.Users.Find(user => user.TwitchUserId == "200").TipBlocked);
        }

        [Test]
        public void SchemaSevenConstraintAllowsInt32RangeAndRetainsPrimaryKeyAndForeignKey()
        {
            Chat();
            Execute(@"INSERT INTO daily_grants(twitch_user_id, local_date, grant_type, free_granted, created_utc)
VALUES ('100', '2026-01-02', 'daily', 2147483647, '2026-01-02T00:00:00.0000000Z');");
            Assert.AreEqual(2, Count("daily_grants"));

            Assert.Throws<SQLiteException>(() => Execute(@"INSERT INTO daily_grants(twitch_user_id, local_date, grant_type, free_granted, created_utc)
VALUES ('100', '2026-01-03', 'daily', 2147483648, '2026-01-03T00:00:00.0000000Z');"));
            Assert.Throws<SQLiteException>(() => Execute(@"INSERT INTO daily_grants(twitch_user_id, local_date, grant_type, free_granted, created_utc)
VALUES ('100', '2026-01-03', 'daily', -1, '2026-01-03T00:00:00.0000000Z');"));
            Assert.Throws<SQLiteException>(() => Execute(@"INSERT INTO daily_grants(twitch_user_id, local_date, grant_type, free_granted, created_utc)
VALUES ('100', '2026-01-02', 'daily', 1, '2026-01-02T00:00:00.0000000Z');"));
            Assert.Throws<SQLiteException>(() => Execute(@"INSERT INTO daily_grants(twitch_user_id, local_date, grant_type, free_granted, created_utc)
VALUES ('missing', '2026-01-03', 'daily', 1, '2026-01-03T00:00:00.0000000Z');"));
            Assert.AreEqual(2, Count("daily_grants"));
        }
    }
}
