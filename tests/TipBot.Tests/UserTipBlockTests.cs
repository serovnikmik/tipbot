using System;
using System.Data.SQLite;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class UserTipBlockTests : TestBase
    {
        private UserTipBlockResult Set(string requestId, bool blocked, string userId = "100", string targetName = null)
        {
            return Engine.SetUserTipBlocked(new UserTipBlockRequest
            {
                RequestId = requestId,
                TwitchUserId = userId,
                TargetName = targetName,
                Blocked = blocked
            });
        }

        private AdminGrantResult Grant(string eventId, int amount)
        {
            return Engine.AdminGrant(new AdminGrantRequest
            {
                EventId = eventId,
                TargetName = "user100",
                Amount = amount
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
        public void VersionFiveMigrationDefaultsUnblockedAndPreservesAllExistingData()
        {
            Chat();
            Donate("block-migration-donation", 100);
            Tip("block-migration-tip");
            Engine.SetAdminUserNote(new AdminUserNoteRequest
            {
                RequestId = "block-migration-note",
                TwitchUserId = "100",
                Note = "preserved"
            });
            Engine.SetTipsPaused(true);
            object created = Scalar("SELECT created_utc FROM users WHERE twitch_user_id = '100';");
            object updated = Scalar("SELECT updated_utc FROM users WHERE twitch_user_id = '100';");
            object outboxPayload = Scalar("SELECT payload FROM outbox;");
            Execute(@"
ALTER TABLE users DROP COLUMN tip_blocked;
DROP INDEX ix_ledger_user_event_id;
DELETE FROM schema_migrations WHERE version IN (6, 7, 8);
PRAGMA user_version = 5;");

            Engine = CreateEngine();
            Engine = CreateEngine();

            Assert.AreEqual(8, Convert.ToInt32(Scalar("PRAGMA user_version;")));
            Assert.AreEqual(8, Count("schema_migrations"));
            Assert.AreEqual(0, Convert.ToInt32(Scalar("SELECT tip_blocked FROM users WHERE twitch_user_id = '100';")));
            Assert.IsFalse(Engine.GetAdminPanelSnapshot(0).Users.Single().TipBlocked);
            Assert.AreEqual("user100", Scalar("SELECT login FROM users WHERE twitch_user_id = '100';"));
            Assert.AreEqual("User100", Scalar("SELECT display_name FROM users WHERE twitch_user_id = '100';"));
            Assert.AreEqual("preserved", Scalar("SELECT admin_note FROM users WHERE twitch_user_id = '100';"));
            Assert.AreEqual(created, Scalar("SELECT created_utc FROM users WHERE twitch_user_id = '100';"));
            Assert.AreEqual(updated, Scalar("SELECT updated_utc FROM users WHERE twitch_user_id = '100';"));
            Assert.AreEqual(2, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(9, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(3, Count("ledger"));
            Assert.AreEqual(1, Count("outbox"));
            Assert.AreEqual(outboxPayload, Scalar("SELECT payload FROM outbox;"));
            Assert.AreEqual(4, Count("processed_events"));
            Assert.AreEqual(1, Count("donations"));
            Assert.AreEqual(1, Count("daily_grants"));
            Assert.IsTrue(Engine.GetTipsPaused());
            string schema = Convert.ToString(Scalar("SELECT sql FROM sqlite_master WHERE name = 'users';"));
            StringAssert.Contains("tip_blocked INTEGER NOT NULL DEFAULT 0", schema);
            StringAssert.Contains("tip_blocked IN (0, 1)", schema);
        }

        [Test]
        public void SetByIdAndNormalizedNameReturnsFullUserAndSurvivesRestart()
        {
            Chat();
            Engine.SetAdminUserNote(new AdminUserNoteRequest
            {
                RequestId = "block-full-user-note",
                TwitchUserId = "100",
                Note = "keep me"
            });

            UserTipBlockResult blocked = Set("block-by-id", true);
            Assert.AreEqual(UserTipBlockOutcome.Success, blocked.Outcome);
            Assert.IsFalse(blocked.IsDuplicate);
            Assert.AreEqual("100", blocked.TwitchUserId);
            Assert.AreEqual("user100", blocked.Login);
            Assert.AreEqual("User100", blocked.TargetDisplayName);
            Assert.AreEqual(3, blocked.FreeBalance);
            Assert.AreEqual(3, blocked.PaidBalance);
            Assert.AreEqual("keep me", blocked.Note);
            Assert.IsTrue(blocked.TipBlocked);
            Assert.AreEqual(1, Convert.ToInt32(Scalar("SELECT tip_blocked FROM users WHERE twitch_user_id = '100';")));

            Engine = CreateEngine();
            AdminUserEntry snapshot = Engine.GetAdminPanelSnapshot(0).Users.Single();
            Assert.IsTrue(snapshot.TipBlocked);
            Assert.AreEqual("keep me", snapshot.Note);

            UserTipBlockResult unblocked = Set("block-by-name", false, null, "  UsEr100  ");
            Assert.AreEqual(UserTipBlockOutcome.Success, unblocked.Outcome);
            Assert.AreEqual("100", unblocked.TwitchUserId);
            Assert.IsFalse(unblocked.TipBlocked);
            Engine = CreateEngine();
            Assert.IsFalse(Engine.GetAdminPanelSnapshot(0).Users.Single().TipBlocked);
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void ExactlyOneValidSelectorIsRequiredAndConstraintRejectsNonBooleanValues()
        {
            Chat();
            long processed = Count("processed_events");
            Assert.Throws<ArgumentException>(() => Set("block-no-selector", true, null, null));
            Assert.Throws<ArgumentException>(() => Set("block-two-selectors", true, "100", "user100"));
            Assert.Throws<ArgumentException>(() => Set("block-nonnumeric", true, "user100", null));
            Assert.Throws<ArgumentException>(() => Set("block-empty-request", true, null, null));
            Assert.Throws<ArgumentNullException>(() => Engine.SetUserTipBlocked(null));
            Assert.Throws<ArgumentException>(() => Engine.SetUserTipBlocked(new UserTipBlockRequest
            {
                TwitchUserId = "100",
                Blocked = true
            }));
            Assert.AreEqual(processed, Count("processed_events"));
            Assert.AreEqual(0, Convert.ToInt32(Scalar("SELECT tip_blocked FROM users;")));
            Assert.Throws<SQLiteException>(() => Execute("UPDATE users SET tip_blocked = 2 WHERE twitch_user_id = '100';"));
            Assert.Throws<SQLiteException>(() => Execute("UPDATE users SET tip_blocked = NULL WHERE twitch_user_id = '100';"));
        }

        [Test]
        public void UnknownAndAmbiguousSelectorsDoNotCreateUsersOrFinancialRows()
        {
            UserTipBlockResult unknownId = Set("block-unknown-id", true, "999");
            UserTipBlockResult unknownName = Set("block-unknown-name", true, null, "nobody");
            Chat();
            Chat("200", login: "other200", displayName: "user100");
            long ledger = Count("ledger");
            long outbox = Count("outbox");

            UserTipBlockResult ambiguous = Set("block-ambiguous", true, null, "USER100");
            UserTipBlockResult duplicate = Set("block-ambiguous", false, "100");

            Assert.AreEqual(UserTipBlockOutcome.UnknownUser, unknownId.Outcome);
            Assert.AreEqual("999", unknownId.TwitchUserId);
            Assert.AreEqual(UserTipBlockOutcome.UnknownUser, unknownName.Outcome);
            Assert.AreEqual(UserTipBlockOutcome.AmbiguousUser, ambiguous.Outcome);
            Assert.AreEqual(UserTipBlockOutcome.AmbiguousUser, duplicate.Outcome);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(2, Count("users"));
            Assert.AreEqual(ledger, Count("ledger"));
            Assert.AreEqual(outbox, Count("outbox"));
            Assert.AreEqual(3, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM processed_events WHERE event_type = 'user-tip-block';")));
            Assert.IsFalse(Engine.GetAdminPanelSnapshot(0).Users.Any(u => u.TipBlocked));
        }

        [Test]
        public void DuplicateAndConcurrentRequestIdSetDesiredStateExactlyOnce()
        {
            Chat();
            UserTipBlockResult first = Set("block-duplicate", true);
            UserTipBlockResult duplicate = Set("block-duplicate", false, "999");
            Assert.IsFalse(first.IsDuplicate);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual("100", duplicate.TwitchUserId);
            Assert.IsTrue(duplicate.TipBlocked);
            Assert.IsTrue(Engine.GetAdminPanelSnapshot(0).Users.Single().TipBlocked);

            TipBotEngine[] engines = Enumerable.Range(0, 6).Select(_ => CreateEngine()).ToArray();
            var results = new UserTipBlockResult[24];
            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = engines.Length }, i =>
            {
                results[i] = engines[i % engines.Length].SetUserTipBlocked(new UserTipBlockRequest
                {
                    RequestId = "block-concurrent",
                    TargetName = "USER100",
                    Blocked = true
                });
            });

            Assert.IsTrue(results.All(r => r.Outcome == UserTipBlockOutcome.Success));
            Assert.AreEqual(1, results.Count(r => !r.IsDuplicate));
            Assert.IsTrue(results.All(r => r.TipBlocked));
            Assert.AreEqual(2, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM processed_events WHERE event_type = 'user-tip-block';")));
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void RepeatingDesiredStateWithNewRequestIsIdempotentAndDoesNotRewriteUser()
        {
            Chat();
            UserTipBlockResult first = Set("block-desired-first", false);
            object updated = Scalar("SELECT updated_utc FROM users WHERE twitch_user_id = '100';");
            Clock.UtcNow = Clock.UtcNow.AddMinutes(1);
            UserTipBlockResult second = Set("block-desired-second", false);

            Assert.AreEqual(UserTipBlockOutcome.Success, first.Outcome);
            Assert.AreEqual(UserTipBlockOutcome.Success, second.Outcome);
            Assert.IsFalse(second.IsDuplicate);
            Assert.AreEqual(updated, Scalar("SELECT updated_utc FROM users WHERE twitch_user_id = '100';"));
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
            Assert.AreEqual(2, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM processed_events WHERE event_type = 'user-tip-block';")));
        }

        [Test]
        public void BlockedTipSavesResultWithoutBalanceLedgerOutboxOrColorSideEffects()
        {
            Chat();
            Donate("block-spend-funds", 50);
            TipResult oldSuccess = Tip("block-existing-outbox");
            Set("block-spend-set", true);
            long ledger = Count("ledger");
            long outbox = Count("outbox");
            object payload = Scalar("SELECT payload FROM outbox WHERE outbox_id = $id;",
                new SQLiteParameter("$id", oldSuccess.OutboxId));
            object status = Scalar("SELECT status FROM outbox WHERE outbox_id = $id;",
                new SQLiteParameter("$id", oldSuccess.OutboxId));

            TipResult blocked = Engine.ConsumeTip(new TipRequest
            {
                EventId = "block-spend-tip",
                TwitchUserId = "100",
                ChatColor = "#A1B2C3"
            });

            Assert.AreEqual(TipOutcome.Blocked, blocked.Outcome);
            Assert.AreEqual(BalanceKind.None, blocked.SpentBalance);
            Assert.AreEqual(2, blocked.FreeBalance);
            Assert.AreEqual(6, blocked.PaidBalance);
            Assert.IsNull(blocked.OutboxId);
            Assert.IsNull(blocked.AlertText);
            Assert.AreEqual(DBNull.Value, Scalar("SELECT chat_color FROM users WHERE twitch_user_id = '100';"));
            Assert.AreEqual(2, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(6, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(ledger, Count("ledger"));
            Assert.AreEqual(outbox, Count("outbox"));
            Assert.AreEqual(payload, Scalar("SELECT payload FROM outbox WHERE outbox_id = $id;",
                new SQLiteParameter("$id", oldSuccess.OutboxId)));
            Assert.AreEqual(status, Scalar("SELECT status FROM outbox WHERE outbox_id = $id;",
                new SQLiteParameter("$id", oldSuccess.OutboxId)));
            Assert.AreEqual(1, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM processed_events WHERE event_type = 'tip' AND event_key = 'block-spend-tip';")));

            Set("block-spend-clear", false);
            Assert.AreEqual(TipOutcome.Success, Tip("block-after-clear").Outcome);
            Assert.AreEqual(outbox + 1, Count("outbox"));
        }

        [Test]
        public void GlobalPauseHasPriorityAndOldSuccessfulAndBlockedReplaysKeepOriginalOutcomes()
        {
            Chat();
            TipResult success = Tip("block-replay-success");
            Set("block-replay-set", true);
            Engine.SetTipsPaused(true);

            TipResult paused = Tip("block-replay-paused");
            TipResult oldSuccess = Tip("block-replay-success");
            Engine.SetTipsPaused(false);
            TipResult pausedDuplicate = Tip("block-replay-paused");
            TipResult blocked = Tip("block-replay-blocked");
            Set("block-replay-clear", false);
            TipResult blockedDuplicate = Tip("block-replay-blocked");

            Assert.AreEqual(TipOutcome.Paused, paused.Outcome);
            Assert.AreEqual(TipOutcome.Success, oldSuccess.Outcome);
            Assert.IsTrue(oldSuccess.IsDuplicate);
            Assert.AreEqual(success.OutboxId, oldSuccess.OutboxId);
            Assert.AreEqual(TipOutcome.Paused, pausedDuplicate.Outcome);
            Assert.IsTrue(pausedDuplicate.IsDuplicate);
            Assert.AreEqual(TipOutcome.Blocked, blocked.Outcome);
            Assert.AreEqual(TipOutcome.Blocked, blockedDuplicate.Outcome);
            Assert.IsTrue(blockedDuplicate.IsDuplicate);
            Assert.AreEqual(blocked.FreeBalance, blockedDuplicate.FreeBalance);
            Assert.AreEqual(1, Count("outbox"));
            Assert.AreEqual(2, Count("ledger"));
        }

        [Test]
        public void DailyDonationGrantPaidNoteAndIdentityChangesPreserveBlockFlag()
        {
            Chat();
            Tip("block-accrual-initial-tip");
            Set("block-accrual-set", true);
            Clock.UtcNow = Clock.UtcNow.AddDays(1);

            ChatResult daily = Chat(displayName: "RenamedUser");
            DonationResult donation = Donate("block-accrual-donation", 50);
            AdminGrantResult grant = Grant("block-accrual-grant", 2);
            AdminPaidAdjustmentResult paid = Engine.AdjustPaidBalance(new AdminPaidAdjustmentRequest
            {
                RequestId = "block-accrual-paid",
                TwitchUserId = "100",
                Delta = 1
            });
            AdminUserNoteResult note = Engine.SetAdminUserNote(new AdminUserNoteRequest
            {
                RequestId = "block-accrual-note",
                TwitchUserId = "100",
                Note = "still blocked"
            });

            Assert.AreEqual(ChatOutcome.DailyGranted, daily.Outcome);
            Assert.AreEqual(DonationOutcome.Credited, donation.Outcome);
            Assert.AreEqual(AdminGrantOutcome.Success, grant.Outcome);
            Assert.AreEqual(AdminPaidAdjustmentOutcome.Success, paid.Outcome);
            Assert.AreEqual(AdminUserNoteOutcome.Success, note.Outcome);
            Assert.IsTrue(note.TipBlocked);
            AdminUserEntry user = Engine.GetAdminPanelSnapshot(0).Users.Single();
            Assert.IsTrue(user.TipBlocked);
            Assert.AreEqual("RenamedUser", user.DisplayName);
            Assert.AreEqual("still blocked", user.Note);
            Assert.AreEqual(3, user.FreeBalance);
            Assert.AreEqual(9, user.PaidBalance);
            Assert.AreEqual(1, Count("outbox"));
        }
    }
}
