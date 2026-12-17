using System;
using System.Data.SQLite;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class AdminPanelTests : TestBase
    {
        private AdminPaidAdjustmentResult Adjust(string requestId, int delta, string userId = "100")
        {
            return Engine.AdjustPaidBalance(new AdminPaidAdjustmentRequest
            {
                RequestId = requestId,
                TwitchUserId = userId,
                Delta = delta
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
        public void VersionTwoRowsSurviveAdditiveVersionSixMigrationAndReopen()
        {
            Chat();
            Donate("v2-donation", 100);
            Execute(@"
DROP TABLE donations;
DROP TABLE app_state;
CREATE TABLE daily_grants_old (
    twitch_user_id TEXT NOT NULL REFERENCES users(twitch_user_id) ON DELETE CASCADE,
    local_date TEXT NOT NULL,
    grant_type TEXT NOT NULL CHECK (grant_type IN ('initial', 'daily')),
    free_granted INTEGER NOT NULL CHECK (free_granted IN (0, 1)),
    created_utc TEXT NOT NULL,
    PRIMARY KEY (twitch_user_id, local_date)
);
INSERT INTO daily_grants_old
SELECT twitch_user_id, local_date, grant_type,
       CASE WHEN free_granted > 1 THEN 1 ELSE free_granted END, created_utc
FROM daily_grants;
DROP TABLE daily_grants;
ALTER TABLE daily_grants_old RENAME TO daily_grants;
ALTER TABLE users DROP COLUMN admin_note;
ALTER TABLE users DROP COLUMN tip_blocked;
DROP INDEX ix_ledger_user_event_id;
DELETE FROM schema_migrations WHERE version IN (3, 4, 5, 6, 7, 8);
PRAGMA user_version = 2;");

            Engine = CreateEngine();
            Engine = CreateEngine();

            Assert.AreEqual(8, Convert.ToInt32(Scalar("PRAGMA user_version;")));
            Assert.AreEqual(8, Count("schema_migrations"));
            Assert.AreEqual(1, Count("users"));
            Assert.AreEqual(9, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual("0", Scalar("SELECT value FROM app_state WHERE key = 'tips_paused';"));
        }

        [Test]
        public void PausePersistsAcrossRestartWithoutMigrationResettingIt()
        {
            Assert.IsFalse(Engine.GetTipsPaused());
            Engine.SetTipsPaused(true);
            Engine = CreateEngine();

            Assert.IsTrue(Engine.GetTipsPaused());
            Assert.IsTrue(Engine.GetAdminPanelSnapshot(0).Paused);
            Assert.AreEqual("1", Scalar("SELECT value FROM app_state WHERE key = 'tips_paused';"));

            Engine.SetTipsPaused(false);
            Engine = CreateEngine();
            Assert.IsFalse(Engine.GetTipsPaused());
        }

        [Test]
        public void PausedTipHasNoSideEffectsAndDuplicateStaysPausedAfterResume()
        {
            Chat();
            Donate("pause-funds", 50);
            Engine.SetTipsPaused(true);

            TipResult paused = Engine.ConsumeTip(new TipRequest
            {
                EventId = "paused-tip",
                TwitchUserId = "100",
                ChatColor = "#A1B2C3"
            });

            Assert.AreEqual(TipOutcome.Paused, paused.Outcome);
            Assert.AreEqual(BalanceKind.None, paused.SpentBalance);
            Assert.AreEqual(3, paused.FreeBalance);
            Assert.AreEqual(6, paused.PaidBalance);
            Assert.IsNull(paused.OutboxId);
            Assert.IsNull(paused.AlertText);
            Assert.AreEqual(DBNull.Value, Scalar("SELECT chat_color FROM users WHERE twitch_user_id = '100';"));
            Assert.AreEqual(2, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
            Assert.AreEqual(3, Count("processed_events"));

            Engine.SetTipsPaused(false);
            TipResult duplicate = Tip("paused-tip");
            Assert.AreEqual(TipOutcome.Paused, duplicate.Outcome);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(paused.FreeBalance, duplicate.FreeBalance);
            Assert.AreEqual(paused.PaidBalance, duplicate.PaidBalance);
            Assert.AreEqual(2, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));

            TipResult resumed = Tip("resumed-tip");
            Assert.AreEqual(TipOutcome.Success, resumed.Outcome);
            Assert.AreEqual(BalanceKind.Free, resumed.SpentBalance);
            Assert.AreEqual(1, Count("outbox"));
        }

        [Test]
        public void OldSuccessfulDuplicateRemainsSuccessfulWhilePaused()
        {
            Chat();
            TipResult first = Tip("successful-before-pause");
            Engine.SetTipsPaused(true);

            TipResult duplicate = Tip("successful-before-pause");

            Assert.AreEqual(TipOutcome.Success, duplicate.Outcome);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(first.OutboxId, duplicate.OutboxId);
            Assert.AreEqual(first.FreeBalance, duplicate.FreeBalance);
            Assert.AreEqual(1, Count("outbox"));
            Assert.AreEqual(2, Count("ledger"));
        }

        [Test]
        public void DonationsAdminGrantsAndAdjustmentsContinueWhileTipsArePaused()
        {
            Chat();
            Engine.SetTipsPaused(true);

            DonationResult donation = Donate("paused-donation", 50);
            AdminGrantResult grant = Grant("paused-grant", 2);
            AdminPaidAdjustmentResult adjustment = Adjust("paused-adjustment", 1);
            TipResult tip = Tip("still-paused");

            Assert.AreEqual(DonationOutcome.Credited, donation.Outcome);
            Assert.AreEqual(AdminGrantOutcome.Success, grant.Outcome);
            Assert.AreEqual(AdminPaidAdjustmentOutcome.Success, adjustment.Outcome);
            Assert.AreEqual(TipOutcome.Paused, tip.Outcome);
            Assert.AreEqual(3, tip.FreeBalance);
            Assert.AreEqual(9, tip.PaidBalance);
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void PlusAndMinusAdjustOnlyPaidBalanceWithLedgerAndNoOutbox()
        {
            Chat();

            AdminPaidAdjustmentResult plus = Adjust("adjust-plus", 1);
            AdminPaidAdjustmentResult minus = Adjust("adjust-minus", -1);

            Assert.AreEqual(AdminPaidAdjustmentOutcome.Success, plus.Outcome);
            Assert.AreEqual("100", plus.TwitchUserId);
            Assert.AreEqual("User100", plus.TargetDisplayName);
            Assert.AreEqual(3, plus.FreeBalance);
            Assert.AreEqual(4, plus.PaidBalance);
            Assert.AreEqual(AdminPaidAdjustmentOutcome.Success, minus.Outcome);
            Assert.AreEqual(3, minus.FreeBalance);
            Assert.AreEqual(3, minus.PaidBalance);
            Assert.AreEqual(0, Count("outbox"));
            Assert.AreEqual(3, Count("ledger"));
            Assert.AreEqual(2, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-panel-adjust' AND reason = 'admin-panel-adjust' AND free_delta = 0;")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar(
                "SELECT paid_delta FROM ledger WHERE event_type = 'admin-panel-adjust' AND event_key = 'adjust-plus';")));
            Assert.AreEqual(-1, Convert.ToInt64(Scalar(
                "SELECT paid_delta FROM ledger WHERE event_type = 'admin-panel-adjust' AND event_key = 'adjust-minus';")));
        }

        [Test]
        public void MinusAtZeroReturnsNoBalanceWithoutLedgerAndDuplicateDoesNotSpendLaterCredit()
        {
            Chat();
            Execute("UPDATE users SET paid_balance = 0 WHERE twitch_user_id = '100';");
            AdminPaidAdjustmentResult empty = Adjust("empty-adjustment", -1);

            Assert.AreEqual(AdminPaidAdjustmentOutcome.NoBalance, empty.Outcome);
            Assert.AreEqual("100", empty.TwitchUserId);
            Assert.AreEqual("User100", empty.TargetDisplayName);
            Assert.AreEqual(3, empty.FreeBalance);
            Assert.AreEqual(0, empty.PaidBalance);
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(2, Count("processed_events"));
            Assert.AreEqual(0, Count("outbox"));

            Adjust("credit-after-empty", 1);
            AdminPaidAdjustmentResult duplicate = Adjust("empty-adjustment", -1);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(AdminPaidAdjustmentOutcome.NoBalance, duplicate.Outcome);
            Assert.AreEqual(0, duplicate.PaidBalance);
            Assert.AreEqual(1, Engine.GetBalances("100").PaidBalance);
        }

        [Test]
        public void UnknownAdjustmentDoesNotCreateUserOrLedger()
        {
            AdminPaidAdjustmentResult result = Adjust("unknown-adjustment", 1, "missing");

            Assert.AreEqual(AdminPaidAdjustmentOutcome.UnknownUser, result.Outcome);
            Assert.AreEqual("missing", result.TwitchUserId);
            Assert.AreEqual(0, result.FreeBalance);
            Assert.AreEqual(0, result.PaidBalance);
            Assert.AreEqual(0, Count("users"));
            Assert.AreEqual(0, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
            Assert.AreEqual(1, Count("processed_events"));
        }

        [Test]
        public void DuplicateAdjustmentReturnsOriginalResultWithoutChangingBalance()
        {
            Chat();
            AdminPaidAdjustmentResult first = Adjust("duplicate-adjustment", 1);
            AdminPaidAdjustmentResult duplicate = Adjust("duplicate-adjustment", -1, "other-user");

            Assert.IsFalse(first.IsDuplicate);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(AdminPaidAdjustmentOutcome.Success, duplicate.Outcome);
            Assert.AreEqual("100", duplicate.TwitchUserId);
            Assert.AreEqual(4, duplicate.PaidBalance);
            Assert.AreEqual(4, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(0, Count("outbox"));
            Assert.AreEqual(2, Count("ledger"));
            Assert.AreEqual(2, Count("processed_events"));
        }

        [TestCase(-2)]
        [TestCase(0)]
        [TestCase(2)]
        public void InvalidAdjustmentDeltaIsRejectedBeforeMutation(int delta)
        {
            Chat();
            Assert.Throws<ArgumentOutOfRangeException>(() => Adjust("invalid-delta-" + delta, delta));
            Assert.AreEqual(3, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(1, Count("processed_events"));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void PlusAtLongMaximumRollsBackWithoutProcessedEvent()
        {
            Chat();
            Execute("UPDATE users SET paid_balance = $paid WHERE twitch_user_id = '100';",
                new SQLiteParameter("$paid", long.MaxValue));

            Assert.Throws<OverflowException>(() => Adjust("overflow-adjustment", 1));

            Assert.AreEqual(long.MaxValue, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(1, Count("processed_events"));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void ConcurrentDuplicateAdjustmentChangesBalanceExactlyOnce()
        {
            Chat();
            TipBotEngine[] engines = Enumerable.Range(0, 6).Select(_ => CreateEngine()).ToArray();
            var results = new AdminPaidAdjustmentResult[24];

            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = engines.Length }, i =>
            {
                results[i] = engines[i % engines.Length].AdjustPaidBalance(new AdminPaidAdjustmentRequest
                {
                    RequestId = "concurrent-duplicate-adjustment",
                    TwitchUserId = "100",
                    Delta = 1
                });
            });

            Assert.IsTrue(results.All(r => r.Outcome == AdminPaidAdjustmentOutcome.Success));
            Assert.AreEqual(1, results.Count(r => !r.IsDuplicate));
            Assert.AreEqual(4, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(3, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(2, Count("ledger"));
            Assert.AreEqual(2, Count("processed_events"));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void ConcurrentIndependentDecrementsNeverMakePaidBalanceNegative()
        {
            Chat();
            Grant("decrement-funds", 3);
            TipBotEngine[] engines = Enumerable.Range(0, 6).Select(_ => CreateEngine()).ToArray();
            var results = new AdminPaidAdjustmentResult[18];

            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = engines.Length }, i =>
            {
                results[i] = engines[i % engines.Length].AdjustPaidBalance(new AdminPaidAdjustmentRequest
                {
                    RequestId = "concurrent-decrement-" + i,
                    TwitchUserId = "100",
                    Delta = -1
                });
            });

            Assert.AreEqual(6, results.Count(r => r.Outcome == AdminPaidAdjustmentOutcome.Success));
            Assert.AreEqual(12, results.Count(r => r.Outcome == AdminPaidAdjustmentOutcome.NoBalance));
            BalanceResult balance = Engine.GetBalances("100");
            Assert.AreEqual(0, balance.PaidBalance);
            Assert.AreEqual(3, balance.FreeBalance);
            Assert.AreEqual(8, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void SnapshotUsersAndRecentTipsUseCurrentBalancesAndDescendingLedgerOrder()
        {
            Chat("100", displayName: "First");
            Chat("200", login: "user200", displayName: "Second");
            Tip("recent-first", "100");
            Clock.UtcNow = Clock.UtcNow.AddSeconds(1);
            Tip("recent-second", "200");
            Donate("recent-funds", 50);
            Clock.UtcNow = Clock.UtcNow.AddSeconds(1);
            Tip("recent-first-again", "100");

            AdminPanelSnapshot snapshot = Engine.GetAdminPanelSnapshot(2);

            Assert.AreEqual(2, snapshot.Users.Count);
            AdminUserEntry first = snapshot.Users.Single(u => u.TwitchUserId == "100");
            Assert.AreEqual("user100", first.Login);
            Assert.AreEqual("First", first.DisplayName);
            Assert.AreEqual(1, first.FreeBalance);
            Assert.AreEqual(6, first.PaidBalance);
            Assert.AreEqual(2, snapshot.RecentTips.Count);
            Assert.AreEqual("First", snapshot.RecentTips[0].DisplayName);
            Assert.AreEqual("Second", snapshot.RecentTips[1].DisplayName);
            Assert.AreEqual("pending", snapshot.RecentTips[0].OutboxStatus);
            Assert.AreEqual("pending", snapshot.RecentTips[1].OutboxStatus);
            Assert.AreEqual(Scalar("SELECT created_utc FROM ledger WHERE event_type = 'tip' AND event_key = 'recent-first-again';"),
                snapshot.RecentTips[0].CreatedUtc);
            StringAssert.EndsWith("Z", snapshot.RecentTips[0].CreatedUtc);
        }

        [Test]
        public void SnapshotDefaultRecentLimitIsFiftyAndExplicitLimitsAreValidated()
        {
            Chat();
            Donate("many-recent-funds", 1500);
            for (int i = 0; i < 51; i++) Tip("many-recent-" + i);

            Assert.AreEqual(50, Engine.GetAdminPanelSnapshot(0).RecentTips.Count);
            Assert.AreEqual(1, Engine.GetAdminPanelSnapshot(1).RecentTips.Count);
            Assert.AreEqual(51, Engine.GetAdminPanelSnapshot(100).RecentTips.Count);
            Assert.Throws<ArgumentOutOfRangeException>(() => Engine.GetAdminPanelSnapshot(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => Engine.GetAdminPanelSnapshot(101));
        }

        [Test]
        public void DonationStatsExcludeAdminDailyAdjustmentAndTipLedgerRows()
        {
            Chat();
            Tip("stats-free-tip");
            Tip("stats-free-tip-2");
            Tip("stats-free-tip-3");
            Donate("stats-donation-one", 50);
            Donate("stats-donation-two", 100);
            Tip("stats-paid-tip");
            Grant("stats-admin-grant", 5);
            Adjust("stats-admin-adjustment", 1);
            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            Chat();

            AdminPanelSnapshot snapshot = Engine.GetAdminPanelSnapshot(10);

            Assert.AreEqual("9", snapshot.DonationPaidTotal);
            Assert.AreEqual(4, snapshot.RecentTips.Count);
            Assert.IsFalse(snapshot.RecentTips.Any(t => t.DisplayName != "User100"));
            Assert.AreEqual(17, Engine.GetBalances("100").PaidBalance);
        }

        [Test]
        public void DonationStatsRemainExactStringBeyondJavaScriptSafeInteger()
        {
            Chat();
            const long beyondJavaScriptSafeInteger = 9007199254740993L;
            Execute(@"
INSERT INTO ledger(twitch_user_id, event_type, event_key, free_delta, paid_delta, reason, created_utc)
VALUES ('100', 'donation', 'large-donation-total', 0, $paid, 'donation', '2026-01-01T20:00:00.0000000Z');",
                new SQLiteParameter("$paid", beyondJavaScriptSafeInteger));

            AdminPanelSnapshot snapshot = Engine.GetAdminPanelSnapshot(0);

            Assert.AreEqual("9007199254740993", snapshot.DonationPaidTotal);
        }
    }
}
