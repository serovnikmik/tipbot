using System;
using System.Collections.Generic;
using System.Data.SQLite;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class SchemaV8Tests : TestBase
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

        private List<string> QueryRows(string sql)
        {
            var rows = new List<string>();
            var builder = new SQLiteConnectionStringBuilder { DataSource = DatabasePath, Version = 3, Pooling = false };
            using (var connection = new SQLiteConnection(builder.ToString()))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                using (SQLiteDataReader reader = command.ExecuteReader())
                    while (reader.Read()) rows.Add(string.Join("|", EnumerableValues(reader)));
            }
            return rows;
        }

        private static IEnumerable<string> EnumerableValues(SQLiteDataReader reader)
        {
            for (int index = 0; index < reader.FieldCount; index++)
                yield return reader.IsDBNull(index) ? "" : Convert.ToString(reader.GetValue(index));
        }

        [Test]
        public void FreshSchemaHasCompositeTipLookupIndexAndUsesItForAdminOrdering()
        {
            Chat("100");
            Tip("schema8-tip");
            Engine = CreateEngine();

            Assert.AreEqual(8, Convert.ToInt32(Scalar("PRAGMA user_version;")));
            Assert.AreEqual(8, Count("schema_migrations"));
            CollectionAssert.AreEqual(
                new[] { "0|1|twitch_user_id", "1|2|event_type", "2|0|ledger_id" },
                QueryRows("PRAGMA index_info('ix_ledger_user_event_id');"));
            string plan = string.Join("\n", QueryRows(@"EXPLAIN QUERY PLAN
SELECT users.twitch_user_id,
       (SELECT MAX(ledger.ledger_id) FROM ledger
        WHERE ledger.twitch_user_id = users.twitch_user_id AND ledger.event_type = 'tip') AS last_tip_ledger_id
FROM users ORDER BY last_tip_ledger_id IS NULL, last_tip_ledger_id DESC;"));
            StringAssert.Contains("ix_ledger_user_event_id", plan);
            Assert.AreEqual("ok", Scalar("PRAGMA integrity_check;"));
        }

        [Test]
        public void MigrationSevenToEightAddsOnlyIndexAndPreservesData()
        {
            Chat("100");
            Chat("200");
            Donate("schema8-donation", 100);
            Tip("schema8-tip-100", "100");
            Tip("schema8-tip-200", "200");
            long users = Count("users");
            long ledger = Count("ledger");
            long outbox = Count("outbox");
            long processed = Count("processed_events");
            Execute(@"DROP INDEX ix_ledger_user_event_id;
DELETE FROM schema_migrations WHERE version = 8;
PRAGMA user_version = 7;");

            Engine = CreateEngine();
            Engine = CreateEngine();

            Assert.AreEqual(8, Convert.ToInt32(Scalar("PRAGMA user_version;")));
            Assert.AreEqual(8, Count("schema_migrations"));
            Assert.AreEqual(1, Convert.ToInt32(Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'ix_ledger_user_event_id';")));
            Assert.AreEqual(users, Count("users"));
            Assert.AreEqual(ledger, Count("ledger"));
            Assert.AreEqual(outbox, Count("outbox"));
            Assert.AreEqual(processed, Count("processed_events"));
            Assert.AreEqual(2, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(2, Engine.GetBalances("200").FreeBalance);
            CollectionAssert.AreEqual(new[] { "200", "100" },
                Engine.GetAdminPanelSnapshot(0).Users.ConvertAll(user => user.TwitchUserId));
            Assert.AreEqual("ok", Scalar("PRAGMA integrity_check;"));
            Assert.IsNull(Scalar("PRAGMA foreign_key_check;"));
        }
    }
}
