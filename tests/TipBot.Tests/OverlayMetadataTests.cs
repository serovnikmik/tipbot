using System;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class OverlayMetadataTests : TestBase
    {
        [Test]
        public void VersionOneRowsSurviveAdditiveVersionFiveMigrationAndReopen()
        {
            File.Delete(DatabasePath);
            File.Delete(DatabasePath + "-wal");
            File.Delete(DatabasePath + "-shm");
            using (var connection = new SQLiteConnection("Data Source=" + DatabasePath + ";Version=3;Pooling=False;"))
            {
                connection.Open();
                using (var command = new SQLiteCommand(@"
CREATE TABLE schema_migrations (version INTEGER PRIMARY KEY, applied_utc TEXT NOT NULL);
CREATE TABLE users (twitch_user_id TEXT PRIMARY KEY, login TEXT NOT NULL, display_name TEXT NOT NULL,
 normalized_login TEXT NOT NULL UNIQUE, normalized_display_name TEXT NOT NULL,
 free_balance INTEGER NOT NULL, paid_balance INTEGER NOT NULL, created_utc TEXT NOT NULL, updated_utc TEXT NOT NULL);
CREATE TABLE daily_grants (twitch_user_id TEXT NOT NULL REFERENCES users(twitch_user_id) ON DELETE CASCADE,
 local_date TEXT NOT NULL, grant_type TEXT NOT NULL, free_granted INTEGER NOT NULL CHECK (free_granted IN (0, 1)),
 created_utc TEXT NOT NULL, PRIMARY KEY (twitch_user_id, local_date));
CREATE TABLE ledger (ledger_id INTEGER PRIMARY KEY AUTOINCREMENT, twitch_user_id TEXT NOT NULL REFERENCES users(twitch_user_id) ON DELETE CASCADE,
 event_type TEXT NOT NULL, event_key TEXT NOT NULL, free_delta INTEGER NOT NULL, paid_delta INTEGER NOT NULL,
 reason TEXT NOT NULL, created_utc TEXT NOT NULL, UNIQUE (event_type, event_key));
CREATE INDEX ix_ledger_user ON ledger(twitch_user_id, ledger_id);
CREATE TABLE outbox (outbox_id INTEGER PRIMARY KEY AUTOINCREMENT, source_event_type TEXT NOT NULL,
 source_event_key TEXT NOT NULL UNIQUE, kind TEXT NOT NULL, payload TEXT NOT NULL, status TEXT NOT NULL,
 attempts INTEGER NOT NULL, available_utc TEXT NOT NULL, claim_token TEXT NULL, claim_until_utc TEXT NULL,
 last_error TEXT NULL, created_utc TEXT NOT NULL, updated_utc TEXT NOT NULL);
INSERT INTO schema_migrations VALUES (1, '2025-01-01T00:00:00.0000000Z');
INSERT INTO users VALUES ('old-user', 'old', 'Old User', 'old', 'old user', 2, 3,
 '2025-01-01T00:00:00.0000000Z', '2025-01-01T00:00:00.0000000Z');
INSERT INTO daily_grants VALUES ('old-user', '2025-01-01', 'initial', 1, '2025-01-01T00:00:00.0000000Z');
INSERT INTO outbox VALUES (7, 'tip', 'old-event', 'tip', 'Old User типнул RAKIYANA', 'pending', 1,
 '2025-01-01T00:00:00.0000000Z', NULL, NULL, NULL,
 '2025-01-01T00:00:00.0000000Z', '2025-01-01T00:00:00.0000000Z');
PRAGMA user_version = 1;", connection)) command.ExecuteNonQuery();
            }

            CreateEngine();
            CreateEngine();
            Assert.AreEqual(8, Convert.ToInt32(Scalar("PRAGMA user_version;")));
            Assert.AreEqual(8, Convert.ToInt32(Scalar("SELECT COUNT(*) FROM schema_migrations;")));
            Assert.AreEqual(1, Count("users"));
            Assert.AreEqual(1, Count("outbox"));
            Assert.AreEqual(1, Count("daily_grants"));
            Assert.AreEqual(2, Engine.GetBalances("old-user").FreeBalance);
            Assert.AreEqual(3, Engine.GetBalances("old-user").PaidBalance);
            Assert.AreEqual(DBNull.Value, Scalar("SELECT twitch_user_id FROM outbox WHERE outbox_id = 7;"));
            Assert.AreEqual(DBNull.Value, Scalar("SELECT user_color FROM outbox WHERE outbox_id = 7;"));
            Assert.AreEqual(DBNull.Value, Scalar("SELECT palette_index FROM outbox WHERE outbox_id = 7;"));
            Assert.AreEqual(DBNull.Value, Scalar("SELECT chat_color FROM users WHERE twitch_user_id = 'old-user';"));
            Assert.AreEqual("", Scalar("SELECT admin_note FROM users WHERE twitch_user_id = 'old-user';"));
            Assert.AreEqual("0", Scalar("SELECT value FROM app_state WHERE key = 'tips_paused';"));
            OutboxItem old = Engine.GetPendingOutbox().Single();
            Assert.AreEqual(7, old.OutboxId);
            Assert.IsNull(old.TwitchUserId);
            Assert.IsNull(old.UserColor);
            Assert.IsNull(old.PaletteIndex);
        }

        [Test]
        public void OfficialChatColorIsNormalizedSnapshottedAndReused()
        {
            Engine.ProcessChatMessage(new ChatMessageRequest
            {
                EventId = "color-chat", TwitchUserId = "100", Login = "user100", DisplayName = "User100",
                ChatColor = "  #a1B2c3 ", IsLive = true
            });
            TipResult tip = Tip("color-tip");
            OutboxItem item = Engine.GetPendingOutbox().Single();
            Assert.AreEqual(tip.OutboxId, item.OutboxId);
            Assert.AreEqual("100", item.TwitchUserId);
            Assert.AreEqual("user100", item.Login);
            Assert.AreEqual("#A1B2C3", item.UserColor);
            Assert.IsNull(item.PaletteIndex);
            Assert.AreEqual("#A1B2C3", Scalar("SELECT chat_color FROM users WHERE twitch_user_id = '100';"));

            OutboxItem claimed = Engine.ClaimOutbox(new OutboxClaimRequest()).Items.Single();
            Engine.RetryOutbox(item.OutboxId, claimed.ClaimToken.Value, "retry", TimeSpan.Zero);
            OutboxItem retried = Engine.ClaimOutbox(new OutboxClaimRequest()).Items.Single();
            Assert.AreEqual(item.UserColor, retried.UserColor);
            Assert.AreEqual(item.PaletteIndex, retried.PaletteIndex);
        }

        [TestCase("")]
        [TestCase("red")]
        [TestCase("#12345")]
        [TestCase("#1234567")]
        [TestCase("#12GG00")]
        public void InvalidColorFallsBackWithoutBreakingTip(string color)
        {
            Engine.ProcessChatMessage(new ChatMessageRequest
            {
                EventId = "invalid-color-" + color, TwitchUserId = "100", Login = "user100", DisplayName = "User100",
                ChatColor = color, IsLive = true
            });
            Assert.IsTrue(Tip("invalid-color-tip").Outcome == TipOutcome.Success);
            OutboxItem item = Engine.GetPendingOutbox().Single();
            Assert.IsNull(item.UserColor);
            Assert.AreEqual(0, item.PaletteIndex);
        }

        [Test]
        public void PaletteCyclesTransactionallyAndPersistsAcrossRetries()
        {
            Chat();
            Donate("palette-fund", 150);
            for (int i = 0; i < 9; i++) Tip("palette-" + i);
            Assert.AreEqual(new int?[] { 0, 1, 2, 3, 4, 5, 6, 7, 0 },
                Engine.GetPendingOutbox().Select(item => item.PaletteIndex).ToArray());
            CreateEngine();
            Assert.AreEqual(new int?[] { 0, 1, 2, 3, 4, 5, 6, 7, 0 },
                Engine.GetPendingOutbox().Select(item => item.PaletteIndex).ToArray());
        }
    }
}
