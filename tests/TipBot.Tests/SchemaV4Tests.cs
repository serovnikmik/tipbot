using System;
using System.Data.SQLite;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class SchemaV4Tests : TestBase
    {
        private void Execute(string sql)
        {
            var builder = new SQLiteConnectionStringBuilder { DataSource = DatabasePath, Version = 3, Pooling = false };
            using (var connection = new SQLiteConnection(builder.ToString()))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                command.ExecuteNonQuery();
            }
        }

        [Test]
        public void VersionThreeMigrationPreservesRowsAndDoesNotBackfillExistingUsers()
        {
            Chat();
            Donate("v3-donation", 50);
            Tip("v3-tip");
            Engine.SetTipsPaused(true);
            Execute(@"
UPDATE users SET free_balance = 2, paid_balance = 7 WHERE twitch_user_id = '100';
DROP TABLE donations;
CREATE TABLE daily_grants_old (
    twitch_user_id TEXT NOT NULL REFERENCES users(twitch_user_id) ON DELETE CASCADE,
    local_date TEXT NOT NULL,
    grant_type TEXT NOT NULL CHECK (grant_type IN ('initial', 'daily')),
    free_granted INTEGER NOT NULL CHECK (free_granted IN (0, 1)),
    created_utc TEXT NOT NULL,
    PRIMARY KEY (twitch_user_id, local_date)
);
INSERT INTO daily_grants_old
SELECT twitch_user_id, local_date, grant_type, 1, created_utc FROM daily_grants;
DROP TABLE daily_grants;
ALTER TABLE daily_grants_old RENAME TO daily_grants;
ALTER TABLE users DROP COLUMN admin_note;
ALTER TABLE users DROP COLUMN tip_blocked;
DROP INDEX ix_ledger_user_event_id;
DELETE FROM schema_migrations WHERE version IN (4, 5, 6, 7, 8);
PRAGMA user_version = 3;");

            Engine = CreateEngine();
            Engine = CreateEngine();

            Assert.AreEqual(8, Convert.ToInt32(Scalar("PRAGMA user_version;")));
            Assert.AreEqual(8, Count("schema_migrations"));
            BalanceResult balance = Engine.GetBalances("100");
            Assert.AreEqual(2, balance.FreeBalance);
            Assert.AreEqual(7, balance.PaidBalance);
            Assert.AreEqual(1, Count("users"));
            Assert.AreEqual(1, Count("daily_grants"));
            Assert.AreEqual(1, Scalar("SELECT free_granted FROM daily_grants;"));
            Assert.AreEqual(3, Count("ledger"));
            Assert.AreEqual(1, Count("outbox"));
            Assert.AreEqual(3, Count("processed_events"));
            Assert.AreEqual(0, Count("donations"));
            Assert.IsTrue(Engine.GetTipsPaused());
            Assert.IsNull(Scalar("PRAGMA foreign_key_check;"));
            StringAssert.Contains("free_granted BETWEEN 0 AND 2147483647",
                Convert.ToString(Scalar("SELECT sql FROM sqlite_master WHERE name = 'daily_grants';")));
        }

        [Test]
        public void RebuiltDailyGrantConstraintAllowsInt32MaximumAndRetainsPrimaryKey()
        {
            Chat();
            Execute(@"
INSERT INTO daily_grants(twitch_user_id, local_date, grant_type, free_granted, created_utc)
VALUES ('100', '2026-01-02', 'daily', 2147483647, '2026-01-02T00:00:00.0000000Z');");
            Assert.AreEqual(2, Count("daily_grants"));

            Assert.Throws<SQLiteException>(() => Execute(@"
INSERT INTO daily_grants(twitch_user_id, local_date, grant_type, free_granted, created_utc)
VALUES ('100', '2026-01-03', 'daily', 2147483648, '2026-01-03T00:00:00.0000000Z');"));
            Assert.Throws<SQLiteException>(() => Execute(@"
INSERT INTO daily_grants(twitch_user_id, local_date, grant_type, free_granted, created_utc)
VALUES ('100', '2026-01-02', 'daily', 1, '2026-01-02T00:00:00.0000000Z');"));
        }
    }
}
