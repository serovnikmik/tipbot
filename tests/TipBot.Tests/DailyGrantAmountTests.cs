using System;
using System.Data.SQLite;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class DailyGrantAmountTests : TestBase
    {
        private static AdminSettingsRequest Settings(int? dailyGrant, string requestId = null,
            int x = 3, int y = 50, int cap = 3, int initialFree = 3, int initialPaid = 3)
        {
            return new AdminSettingsRequest
            {
                RequestId = requestId ?? Guid.NewGuid().ToString("D"),
                PaidTipsPerUnit = x,
                DonationUnitRub = y,
                DailyCap = cap,
                InitialFree = initialFree,
                InitialPaid = initialPaid,
                DailyGrant = dailyGrant
            };
        }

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

        private static AdminUserEntry User(AdminSettingsResult result, string id)
        {
            return result.Users.Single(user => user.TwitchUserId == id);
        }

        [Test]
        public void DefaultDailyGrantIsOneAndLegacyFallbackSurvivesRestart()
        {
            Assert.AreEqual(1, Engine.GetAdminPanelSnapshot(0).DailyGrant);
            Chat();
            Tip("default-spend-1");
            Tip("default-spend-2");
            long ledgerBefore = Count("ledger");
            Clock.UtcNow = Clock.UtcNow.AddDays(1);

            ChatResult granted = Chat();

            Assert.AreEqual(ChatOutcome.DailyGranted, granted.Outcome);
            Assert.AreEqual(1, granted.FreeGranted);
            Assert.AreEqual(2, granted.FreeBalance);
            Assert.AreEqual(3, granted.PaidBalance);
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT free_granted FROM daily_grants WHERE grant_type = 'daily';")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT free_delta FROM ledger WHERE reason = 'daily';")));
            Assert.AreEqual(ledgerBefore + 1, Count("ledger"));

            Engine = CreateEngine();
            Assert.AreEqual(1, Engine.GetAdminPanelSnapshot(0).DailyGrant);
            Assert.AreEqual(2, Engine.GetBalances("100").FreeBalance);
        }

        [Test]
        public void CustomGrantUsesActualClampForBalancesMarkersAndLedgerWithoutTouchingOtherState()
        {
            Engine.SetAdminSettings(Settings(2, cap: 3, initialFree: 0, initialPaid: 5));
            Chat();
            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            ChatResult fromZero = Chat();
            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            ChatResult fromTwo = Chat();

            Assert.AreEqual(2, fromZero.FreeGranted);
            Assert.AreEqual(2, fromZero.FreeBalance);
            Assert.AreEqual(1, fromTwo.FreeGranted);
            Assert.AreEqual(3, fromTwo.FreeBalance);

            Tip("custom-spend-1");
            Tip("custom-spend-2");
            Assert.AreEqual(1, Engine.GetBalances("100").FreeBalance);
            Donate("custom-donation", 50);
            Engine.SetAdminUserNote(new AdminUserNoteRequest { RequestId = "custom-note", TwitchUserId = "100", Note = "unchanged" });
            Engine.SetUserTipBlocked(new UserTipBlockRequest { RequestId = "custom-block", TwitchUserId = "100", Blocked = true });
            long paidBefore = Engine.GetBalances("100").PaidBalance;
            long outboxBefore = Count("outbox");
            long donationsBefore = Count("donations");
            long ledgerBefore = Count("ledger");
            Clock.UtcNow = Clock.UtcNow.AddDays(1);

            ChatResult fromOne = Chat();

            Assert.AreEqual(ChatOutcome.DailyGranted, fromOne.Outcome);
            Assert.AreEqual(2, fromOne.FreeGranted);
            Assert.AreEqual(3, fromOne.FreeBalance);
            Assert.AreEqual(paidBefore, fromOne.PaidBalance);
            Assert.AreEqual(outboxBefore, Count("outbox"));
            Assert.AreEqual(donationsBefore, Count("donations"));
            Assert.AreEqual(ledgerBefore + 1, Count("ledger"));
            AdminUserEntry user = Engine.GetAdminPanelSnapshot(0).Users.Single();
            Assert.AreEqual("unchanged", user.Note);
            Assert.IsTrue(user.TipBlocked);
            Assert.AreEqual(2, Convert.ToInt64(Scalar("SELECT free_granted FROM daily_grants WHERE local_date = '2026-01-02';")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT free_granted FROM daily_grants WHERE local_date = '2026-01-03';")));
            Assert.AreEqual(2, Convert.ToInt64(Scalar("SELECT free_granted FROM daily_grants WHERE local_date = '2026-01-04';")));
            Assert.AreEqual(5, Convert.ToInt64(Scalar("SELECT SUM(free_delta) FROM ledger WHERE reason = 'daily';")));
            Assert.AreEqual(0, Convert.ToInt64(Scalar("SELECT SUM(paid_delta) FROM ledger WHERE reason = 'daily';")));
        }

        [Test]
        public void ZeroGrantWritesOnlyMarkerAndChangingSettingsSameDayDoesNotGrantAgain()
        {
            Engine.SetAdminSettings(Settings(0, cap: 3, initialFree: 1, initialPaid: 4));
            Chat();
            long ledgerBefore = Count("ledger");
            Clock.UtcNow = Clock.UtcNow.AddDays(1);

            ChatResult disabled = Chat();
            ChatResult repeated = Chat();

            Assert.AreEqual(ChatOutcome.DailyCapReached, disabled.Outcome);
            Assert.AreEqual(0, disabled.FreeGranted);
            Assert.AreEqual(1, disabled.FreeBalance);
            Assert.AreEqual(4, disabled.PaidBalance);
            Assert.AreEqual(ChatOutcome.AlreadyProcessed, repeated.Outcome);
            Assert.AreEqual(2, Count("daily_grants"));
            Assert.AreEqual(0, Convert.ToInt64(Scalar("SELECT free_granted FROM daily_grants WHERE grant_type = 'daily';")));
            Assert.AreEqual(ledgerBefore, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));

            Engine.SetAdminSettings(Settings(2, cap: 3, initialFree: 1, initialPaid: 4));
            Assert.AreEqual(ChatOutcome.AlreadyProcessed, Chat().Outcome);
            Assert.AreEqual(1, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(2, Count("daily_grants"));

            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            ChatResult enabledNextDay = Chat();
            Assert.AreEqual(2, enabledNextDay.FreeGranted);
            Assert.AreEqual(3, enabledNextDay.FreeBalance);
            Assert.AreEqual(ledgerBefore + 1, Count("ledger"));
        }

        [Test]
        public void GrantGreaterThanCapClampsToCapAndAtCapWritesNoLedger()
        {
            Engine.SetAdminSettings(Settings(int.MaxValue, cap: 3, initialFree: 0, initialPaid: 2));
            Chat();
            Clock.UtcNow = Clock.UtcNow.AddDays(1);

            ChatResult granted = Chat();
            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            ChatResult capped = Chat();

            Assert.AreEqual(3, granted.FreeGranted);
            Assert.AreEqual(3, granted.FreeBalance);
            Assert.AreEqual(2, granted.PaidBalance);
            Assert.AreEqual(3, Convert.ToInt64(Scalar("SELECT free_granted FROM daily_grants WHERE local_date = '2026-01-02';")));
            Assert.AreEqual(3, Convert.ToInt64(Scalar("SELECT free_delta FROM ledger WHERE reason = 'daily';")));
            Assert.AreEqual(ChatOutcome.DailyCapReached, capped.Outcome);
            Assert.AreEqual(0, capped.FreeGranted);
            Assert.AreEqual(3, capped.FreeBalance);
            Assert.AreEqual(2, capped.PaidBalance);
            Assert.AreEqual(0, Convert.ToInt64(Scalar("SELECT free_granted FROM daily_grants WHERE local_date = '2026-01-03';")));
            Assert.AreEqual(2, Count("ledger"));
            Assert.AreEqual(3, Count("daily_grants"));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void OfflineDuplicateAndSameDayMessagesGrantAtMostOnce()
        {
            Engine.SetAdminSettings(Settings(2, cap: 3, initialFree: 0, initialPaid: 0));
            Chat();
            Clock.UtcNow = Clock.UtcNow.AddDays(1);

            ChatResult offline = Chat(isLive: false);
            Assert.AreEqual(ChatOutcome.Offline, offline.Outcome);
            Assert.AreEqual(1, Count("daily_grants"));
            Assert.AreEqual(0, Engine.GetBalances("100").FreeBalance);

            var request = new ChatMessageRequest
            {
                EventId = "custom-daily-duplicate",
                TwitchUserId = "100",
                Login = "user100",
                DisplayName = "User100",
                IsLive = true
            };
            ChatResult granted = Engine.ProcessChatMessage(request);
            ChatResult duplicate = Engine.ProcessChatMessage(request);
            ChatResult sameDay = Chat();

            Assert.AreEqual(ChatOutcome.DailyGranted, granted.Outcome);
            Assert.AreEqual(2, granted.FreeGranted);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(ChatOutcome.DailyGranted, duplicate.Outcome);
            Assert.AreEqual(2, duplicate.FreeGranted);
            Assert.AreEqual(ChatOutcome.AlreadyProcessed, sameDay.Outcome);
            Assert.AreEqual(0, sameDay.FreeGranted);
            Assert.AreEqual(2, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(2, Count("daily_grants"));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM daily_grants WHERE grant_type = 'daily' AND free_granted = 2;")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE reason = 'daily' AND free_delta = 2;")));
            Assert.AreEqual(2, Count("ledger"));
        }

        [Test]
        public void ConcurrentExistingUserMessagesApplyOneCustomGrant()
        {
            Engine.SetAdminSettings(Settings(2, cap: 5, initialFree: 0, initialPaid: 1));
            Chat();
            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            TipBotEngine[] engines = Enumerable.Range(0, 6).Select(_ => CreateEngine()).ToArray();
            var results = new ChatResult[18];

            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = engines.Length }, i =>
            {
                results[i] = engines[i % engines.Length].ProcessChatMessage(new ChatMessageRequest
                {
                    EventId = "custom-concurrent-" + i,
                    TwitchUserId = "100",
                    Login = "user100",
                    DisplayName = "User100",
                    IsLive = true
                });
            });

            Assert.AreEqual(1, results.Count(result => result.Outcome == ChatOutcome.DailyGranted));
            Assert.AreEqual(results.Length - 1, results.Count(result => result.Outcome == ChatOutcome.AlreadyProcessed));
            Assert.AreEqual(2, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(1, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM daily_grants WHERE grant_type = 'daily' AND free_granted = 2;")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE reason = 'daily' AND free_delta = 2 AND paid_delta = 0;")));
            Assert.AreEqual(2, Count("daily_grants"));
            Assert.AreEqual(2, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void InitialBalancesIgnoreDailyGrantAndCustomSettingPersistsAcrossRestart()
        {
            Engine.SetAdminSettings(Settings(9, cap: 5, initialFree: 4, initialPaid: 7));

            ChatResult online = Chat("100");
            ChatResult offline = Chat("200", isLive: false);
            ChatResult repeated = Chat("100");

            Assert.AreEqual(ChatOutcome.Created, online.Outcome);
            Assert.AreEqual(4, online.FreeGranted);
            Assert.AreEqual(4, online.FreeBalance);
            Assert.AreEqual(7, online.PaidBalance);
            Assert.AreEqual(ChatOutcome.Created, offline.Outcome);
            Assert.AreEqual(4, offline.FreeGranted);
            Assert.AreEqual(4, offline.FreeBalance);
            Assert.AreEqual(7, offline.PaidBalance);
            Assert.AreEqual(ChatOutcome.AlreadyProcessed, repeated.Outcome);
            Assert.AreEqual(4, repeated.FreeBalance);
            Assert.AreEqual(2, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM daily_grants WHERE grant_type = 'initial' AND free_granted = 4;")));
            Assert.AreEqual(2, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE reason = 'initial' AND free_delta = 4 AND paid_delta = 7;")));

            Engine = CreateEngine();
            Assert.AreEqual(9, Engine.GetAdminPanelSnapshot(0).DailyGrant);
            Assert.AreEqual("9", Convert.ToString(Scalar("SELECT value FROM app_state WHERE key = 'daily_grant';")));
        }

        [Test]
        public void CapIncreaseOnGrantDayDoesNotCreateSecondGrant()
        {
            Engine.SetAdminSettings(Settings(2, cap: 3, initialFree: 0, initialPaid: 0));
            Chat();
            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            Assert.AreEqual(2, Chat().FreeBalance);

            Engine.SetAdminSettings(Settings(2, cap: 5, initialFree: 0, initialPaid: 0));
            ChatResult sameDay = Chat();
            Assert.AreEqual(ChatOutcome.AlreadyProcessed, sameDay.Outcome);
            Assert.AreEqual(2, sameDay.FreeBalance);
            Assert.AreEqual(2, Count("daily_grants"));

            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            ChatResult nextDay = Chat();
            Assert.AreEqual(2, nextDay.FreeGranted);
            Assert.AreEqual(4, nextDay.FreeBalance);
            Assert.AreEqual(3, Count("daily_grants"));
        }

        [Test]
        public void MissingDailyGrantPreservesCurrentValueThroughConversionAndDuplicateRequests()
        {
            Engine.SetAdminSettings(Settings(4, "legacy-old", cap: 5));
            Chat();
            Execute("UPDATE users SET free_balance = 4, paid_balance = 0 WHERE twitch_user_id = '100';");
            long ledgerBefore = Count("ledger");

            AdminSettingsResult saved = Engine.SetAdminSettings(Settings(null, "legacy-conversion",
                x: 4, y: 40, cap: 3));

            Assert.AreEqual(4, saved.DailyGrant);
            Assert.AreEqual(3, User(saved, "100").FreeBalance);
            Assert.AreEqual(1, User(saved, "100").PaidBalance);
            Assert.AreEqual(ledgerBefore + 1, Count("ledger"));
            Assert.AreEqual(4, Engine.GetAdminPanelSnapshot(0).DailyGrant);
            Assert.AreEqual("4", Convert.ToString(Scalar("SELECT value FROM app_state WHERE key = 'daily_grant';")));

            AdminSettingsResult duplicate = Engine.SetAdminSettings(Settings(0, "legacy-conversion",
                x: 9, y: 90, cap: 1, initialFree: 0, initialPaid: 0));

            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(4, duplicate.DailyGrant);
            Assert.AreEqual(4, duplicate.PaidTipsPerUnit);
            Assert.AreEqual(40, duplicate.DonationUnitRub);
            Assert.AreEqual(3, duplicate.DailyCap);
            Assert.AreEqual(3, User(duplicate, "100").FreeBalance);
            Assert.AreEqual(1, User(duplicate, "100").PaidBalance);
            Assert.AreEqual(ledgerBefore + 1, Count("ledger"));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM processed_events WHERE event_type = 'admin-panel-settings' AND event_key = 'legacy-conversion';")));
        }

        [Test]
        public void NegativeDailyGrantIsRejectedWithoutChangingSettingsOrBalances()
        {
            Engine.SetAdminSettings(Settings(4, "invalid-old", x: 4, y: 40, cap: 4, initialFree: 2, initialPaid: 5));
            Chat();
            long processed = Count("processed_events");
            long ledger = Count("ledger");

            Assert.Throws<ArgumentOutOfRangeException>(() => Engine.SetAdminSettings(Settings(-1,
                "invalid-negative", x: 8, y: 80, cap: 2, initialFree: 1, initialPaid: 0)));

            AdminPanelSnapshot snapshot = Engine.GetAdminPanelSnapshot(0);
            Assert.AreEqual(4, snapshot.DailyGrant);
            Assert.AreEqual(4, snapshot.PaidTipsPerUnit);
            Assert.AreEqual(40, snapshot.DonationUnitRub);
            Assert.AreEqual(4, snapshot.DailyCap);
            Assert.AreEqual(2, snapshot.InitialFree);
            Assert.AreEqual(5, snapshot.InitialPaid);
            Assert.AreEqual(2, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(5, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(processed, Count("processed_events"));
            Assert.AreEqual(ledger, Count("ledger"));
            Assert.AreEqual("4", Convert.ToString(Scalar("SELECT value FROM app_state WHERE key = 'daily_grant';")));
        }
    }
}
