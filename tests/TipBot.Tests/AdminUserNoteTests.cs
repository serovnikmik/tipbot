using System;
using System.Data.SQLite;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class AdminUserNoteTests : TestBase
    {
        private AdminUserNoteResult Set(string requestId, string note, string userId = "100")
        {
            return Engine.SetAdminUserNote(new AdminUserNoteRequest
            {
                RequestId = requestId,
                TwitchUserId = userId,
                Note = note
            });
        }

        private void Execute(string sql, params SQLiteParameter[] parameters)
        {
            var builder = new SQLiteConnectionStringBuilder { DataSource = DatabasePath, Version = 3, Pooling = false };
            using (var connection = new SQLiteConnection(builder.ToString()))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                if (parameters != null) command.Parameters.AddRange(parameters);
                command.ExecuteNonQuery();
            }
        }

        [Test]
        public void VersionFourMigrationAddsEmptyNoteAndPreservesExistingData()
        {
            Chat();
            Donate("note-migration-donation", 100);
            Tip("note-migration-tip");
            object created = Scalar("SELECT created_utc FROM users WHERE twitch_user_id = '100';");
            object updated = Scalar("SELECT updated_utc FROM users WHERE twitch_user_id = '100';");
            Execute(@"
ALTER TABLE users DROP COLUMN admin_note;
ALTER TABLE users DROP COLUMN tip_blocked;
DROP INDEX ix_ledger_user_event_id;
DELETE FROM schema_migrations WHERE version IN (5, 6, 7, 8);
PRAGMA user_version = 4;");

            Engine = CreateEngine();
            Engine = CreateEngine();

            Assert.AreEqual(8, Convert.ToInt32(Scalar("PRAGMA user_version;")));
            Assert.AreEqual(8, Count("schema_migrations"));
            Assert.AreEqual("", Scalar("SELECT admin_note FROM users WHERE twitch_user_id = '100';"));
            Assert.AreEqual("user100", Scalar("SELECT login FROM users WHERE twitch_user_id = '100';"));
            Assert.AreEqual("User100", Scalar("SELECT display_name FROM users WHERE twitch_user_id = '100';"));
            Assert.AreEqual(created, Scalar("SELECT created_utc FROM users WHERE twitch_user_id = '100';"));
            Assert.AreEqual(updated, Scalar("SELECT updated_utc FROM users WHERE twitch_user_id = '100';"));
            Assert.AreEqual(2, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(9, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(3, Count("ledger"));
            Assert.AreEqual(1, Count("outbox"));
            Assert.AreEqual(3, Count("processed_events"));
            Assert.AreEqual(1, Count("donations"));
            string schema = Convert.ToString(Scalar("SELECT sql FROM sqlite_master WHERE name = 'users';"));
            StringAssert.Contains("admin_note TEXT NOT NULL DEFAULT ''", schema);
            StringAssert.Contains("length(admin_note) <= 1000", schema);
        }

        [Test]
        public void UnicodeMultilineNotePersistsClearsAndPreservesIdentityAndBalances()
        {
            Chat();
            Donate("note-preserve-funds", 100);
            long ledger = Count("ledger");
            long outbox = Count("outbox");
            const string note = "  Первая строка 😀\r\n第二行\twith trailing spaces  ";

            AdminUserNoteResult saved = Set("note-preserve-save", note);
            Assert.AreEqual(AdminUserNoteOutcome.Success, saved.Outcome);
            Assert.IsFalse(saved.IsDuplicate);
            Assert.AreEqual(note, saved.Note);
            Assert.AreEqual("user100", saved.Login);
            Assert.AreEqual("User100", saved.TargetDisplayName);
            Assert.AreEqual(3, saved.FreeBalance);
            Assert.AreEqual(9, saved.PaidBalance);
            Assert.AreEqual(note, Scalar("SELECT admin_note FROM users WHERE twitch_user_id = '100';"));

            Engine = CreateEngine();
            Assert.AreEqual(note, Engine.GetAdminPanelSnapshot(0).Users.Single().Note);
            Chat(displayName: "RenamedUser");
            Assert.AreEqual(note, Engine.GetAdminPanelSnapshot(0).Users.Single().Note);
            Assert.AreEqual(3, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(9, Engine.GetBalances("100").PaidBalance);

            AdminUserNoteResult cleared = Set("note-preserve-clear", "");
            Assert.AreEqual(AdminUserNoteOutcome.Success, cleared.Outcome);
            Assert.AreEqual("", cleared.Note);
            Engine = CreateEngine();
            AdminUserEntry user = Engine.GetAdminPanelSnapshot(0).Users.Single();
            Assert.AreEqual("", user.Note);
            Assert.AreEqual("RenamedUser", user.DisplayName);
            Assert.AreEqual(3, user.FreeBalance);
            Assert.AreEqual(9, user.PaidBalance);
            Assert.AreEqual(ledger, Count("ledger"));
            Assert.AreEqual(outbox, Count("outbox"));
        }

        [Test]
        public void NoteLimitsNulAndNumericIdentityAreValidatedWithoutMutation()
        {
            Chat();
            string exact = new string('x', 998) + "😀";
            Assert.AreEqual(1000, exact.Length);
            Assert.AreEqual(AdminUserNoteOutcome.Success, Set("note-exact-limit", exact).Outcome);
            Assert.AreEqual(exact, Engine.GetAdminPanelSnapshot(0).Users.Single().Note);

            Assert.Throws<ArgumentOutOfRangeException>(() => Set("note-too-long", new string('x', 1001)));
            Assert.Throws<ArgumentException>(() => Set("note-nul", "before\0after"));
            Assert.Throws<ArgumentNullException>(() => Set("note-null", null));
            Assert.Throws<ArgumentException>(() => Set("note-nonnumeric", "changed", "user100"));
            Assert.AreEqual(exact, Engine.GetAdminPanelSnapshot(0).Users.Single().Note);
            Assert.AreEqual(2, Count("processed_events"));
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
            Assert.Throws<SQLiteException>(() => Execute(
                "UPDATE users SET admin_note = $note WHERE twitch_user_id = '100';",
                new SQLiteParameter("$note", new string('x', 1001))));
        }

        [Test]
        public void UnknownUserDoesNotCreateRowsAndDuplicateKeepsOriginalUnknownResult()
        {
            AdminUserNoteResult unknown = Set("note-unknown", "not created", "999");
            AdminUserNoteResult duplicate = Set("note-unknown", "different", "100");

            Assert.AreEqual(AdminUserNoteOutcome.UnknownUser, unknown.Outcome);
            Assert.AreEqual(AdminUserNoteOutcome.UnknownUser, duplicate.Outcome);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual("999", duplicate.TwitchUserId);
            Assert.AreEqual(0, Count("users"));
            Assert.AreEqual(0, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
            Assert.AreEqual(1, Count("processed_events"));
            Assert.AreEqual(1, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM processed_events WHERE event_type = 'admin-panel-note';")));
        }

        [Test]
        public void DuplicateAndConcurrentRequestIdUpdateNoteExactlyOnce()
        {
            Chat();
            AdminUserNoteResult first = Set("note-duplicate", "original");
            AdminUserNoteResult duplicate = Set("note-duplicate", "ignored", "999");
            Assert.IsFalse(first.IsDuplicate);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual("100", duplicate.TwitchUserId);
            Assert.AreEqual("original", duplicate.Note);
            Assert.AreEqual("original", Engine.GetAdminPanelSnapshot(0).Users.Single().Note);

            TipBotEngine[] engines = Enumerable.Range(0, 6).Select(_ => CreateEngine()).ToArray();
            var results = new AdminUserNoteResult[24];
            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = engines.Length }, i =>
            {
                results[i] = engines[i % engines.Length].SetAdminUserNote(new AdminUserNoteRequest
                {
                    RequestId = "note-concurrent",
                    TwitchUserId = "100",
                    Note = "concurrent original"
                });
            });

            Assert.IsTrue(results.All(r => r.Outcome == AdminUserNoteOutcome.Success));
            Assert.AreEqual(1, results.Count(r => !r.IsDuplicate));
            Assert.AreEqual("concurrent original", Engine.GetAdminPanelSnapshot(0).Users.Single().Note);
            Assert.AreEqual(3, Count("processed_events"));
            Assert.AreEqual(2, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM processed_events WHERE event_type = 'admin-panel-note';")));
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
        }
    }
}
