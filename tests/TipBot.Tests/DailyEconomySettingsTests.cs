using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class DailyEconomySettingsTests : TestBase
    {
        private static AdminSettingsRequest Settings(string requestId = null, int x = 3, int y = 50,
            int cap = 3, int initialFree = 3, int initialPaid = 3, int? dailyGrant = null)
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

        private static AdminUserEntry User(AdminSettingsResult result, string id)
        {
            return result.Users.Single(user => user.TwitchUserId == id);
        }

        [Test]
        public void MissingSettingsUseJsonCapAndCompatibleInitialDefaults()
        {
            Engine = CreateEngine(new TipBotSettings { FreeBalanceCap = 7, PaidTipsPerUnit = 4, DonationUnitRub = 40 });

            ChatResult created = Chat();
            AdminPanelSnapshot snapshot = Engine.GetAdminPanelSnapshot(0);

            Assert.AreEqual(3, created.FreeGranted);
            Assert.AreEqual(3, created.FreeBalance);
            Assert.AreEqual(3, created.PaidBalance);
            Assert.AreEqual(7, snapshot.DailyCap);
            Assert.AreEqual(3, snapshot.InitialFree);
            Assert.AreEqual(3, snapshot.InitialPaid);
            Assert.AreEqual(1, snapshot.DailyGrant);
            Assert.AreEqual(7, Engine.GetBalances("100").DailyCap);
            Assert.AreEqual(7, Engine.GetBalances("missing").DailyCap);
        }

        [Test]
        public void CustomInitialBalancesAreExactForOnlineOfflineAndRestartedEngines()
        {
            Engine.SetAdminSettings(Settings(cap: 5, initialFree: 4, initialPaid: 7));
            ChatResult online = Chat("100");
            ChatResult duplicate = Chat("100");
            ChatResult offline = Chat("200", isLive: false);

            Assert.AreEqual(4, online.FreeGranted);
            Assert.AreEqual(4, online.FreeBalance);
            Assert.AreEqual(7, online.PaidBalance);
            Assert.AreEqual(ChatOutcome.AlreadyProcessed, duplicate.Outcome);
            Assert.AreEqual(4, offline.FreeBalance);
            Assert.AreEqual(7, offline.PaidBalance);
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE reason = 'initial' AND free_delta = 4 AND paid_delta = 7 AND twitch_user_id = '100';")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM daily_grants WHERE grant_type = 'initial' AND free_granted = 4 AND twitch_user_id = '200';")));

            Engine = CreateEngine();
            Assert.AreEqual(4, Chat("100").FreeBalance);
            Assert.AreEqual(2, Count("daily_grants"));
            Assert.AreEqual(2, Count("ledger"));
        }

        [Test]
        public void ZeroInitialBalancesStillCreateMarkerAndOneZeroLedgerRow()
        {
            Engine.SetAdminSettings(Settings(cap: 1, initialFree: 0, initialPaid: 0));

            ChatResult created = Chat();
            ChatResult repeated = Chat();
            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            ChatResult nextDay = Chat();

            Assert.AreEqual(ChatOutcome.Created, created.Outcome);
            Assert.AreEqual(0, created.FreeGranted);
            Assert.AreEqual(0, created.FreeBalance);
            Assert.AreEqual(0, created.PaidBalance);
            Assert.AreEqual(ChatOutcome.AlreadyProcessed, repeated.Outcome);
            Assert.AreEqual(0, Convert.ToInt64(Scalar("SELECT free_granted FROM daily_grants;")));
            Assert.AreEqual(0, Convert.ToInt64(Scalar("SELECT free_delta FROM ledger;")));
            Assert.AreEqual(0, Convert.ToInt64(Scalar("SELECT paid_delta FROM ledger;")));
            Assert.AreEqual(ChatOutcome.DailyGranted, nextDay.Outcome);
            Assert.AreEqual(1, nextDay.FreeBalance);
            Assert.AreEqual(2, Count("daily_grants"));
            Assert.AreEqual(2, Count("ledger"));
        }

        [Test]
        public void InitialChangesNeverRewriteExistingUsersOrInitialLedger()
        {
            Chat("100");
            string originalLedger = Convert.ToString(Scalar("SELECT free_delta || ':' || paid_delta || ':' || created_utc FROM ledger WHERE twitch_user_id = '100';"));

            Engine.SetAdminSettings(Settings(cap: 4, initialFree: 2, initialPaid: 9));
            ChatResult created = Chat("200");

            Assert.AreEqual(3, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(3, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(originalLedger, Convert.ToString(Scalar("SELECT free_delta || ':' || paid_delta || ':' || created_utc FROM ledger WHERE twitch_user_id = '100';")));
            Assert.AreEqual(2, created.FreeBalance);
            Assert.AreEqual(9, created.PaidBalance);
        }

        [Test]
        public void CapIncreaseDoesNotBackfillAndDailyGrantUsesRuntimeCap()
        {
            Chat();
            long ledger = Count("ledger");
            AdminSettingsResult increased = Engine.SetAdminSettings(Settings(cap: 5));

            Assert.AreEqual(3, User(increased, "100").FreeBalance);
            Assert.AreEqual(3, User(increased, "100").PaidBalance);
            Assert.AreEqual(ledger, Count("ledger"));
            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            Assert.AreEqual(4, Chat().FreeBalance);
            Assert.AreEqual(0, Chat().FreeGranted);
            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            Assert.AreEqual(5, Chat().FreeBalance);
            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            ChatResult capped = Chat();
            Assert.AreEqual(ChatOutcome.DailyCapReached, capped.Outcome);
            Assert.AreEqual(5, capped.FreeBalance);
            Assert.AreEqual(5, Engine.GetBalances("100").DailyCap);
        }

        [Test]
        public void CapDecreaseConvertsOnlyExcessAndPreservesOtherStateAndStats()
        {
            Chat("100");
            Chat("200");
            Chat("300");
            Donate("cap-donation", 50);
            Tip("cap-tip", "100");
            Engine.SetAdminUserNote(new AdminUserNoteRequest { RequestId = "note-before-cap", TwitchUserId = "300", Note = "keep me" });
            Engine.SetUserTipBlocked(new UserTipBlockRequest { RequestId = "block-before-cap", TwitchUserId = "300", Blocked = true });
            Engine.SetAdminSettings(Settings(cap: 5));
            Execute(@"
UPDATE users SET free_balance = 4, paid_balance = 0 WHERE twitch_user_id = '100';
UPDATE users SET free_balance = 2, paid_balance = 9 WHERE twitch_user_id = '200';
UPDATE users SET free_balance = 5, paid_balance = 2 WHERE twitch_user_id = '300';");
            AdminPanelSnapshot before = Engine.GetAdminPanelSnapshot(0);
            long outbox = Count("outbox");
            long donations = Count("donations");

            AdminSettingsResult result = Engine.SetAdminSettings(Settings(cap: 3));

            Assert.AreEqual(3, User(result, "100").FreeBalance);
            Assert.AreEqual(1, User(result, "100").PaidBalance);
            Assert.AreEqual(2, User(result, "200").FreeBalance);
            Assert.AreEqual(9, User(result, "200").PaidBalance);
            Assert.AreEqual(3, User(result, "300").FreeBalance);
            Assert.AreEqual(4, User(result, "300").PaidBalance);
            Assert.AreEqual("keep me", User(result, "300").Note);
            Assert.IsTrue(User(result, "300").TipBlocked);
            Assert.AreEqual(2, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE reason = 'daily-cap-decrease';")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE reason = 'daily-cap-decrease' AND free_delta = -1 AND paid_delta = 1 AND twitch_user_id = '100';")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE reason = 'daily-cap-decrease' AND free_delta = -2 AND paid_delta = 2 AND twitch_user_id = '300';")));
            Assert.AreEqual(outbox, Count("outbox"));
            Assert.AreEqual(donations, Count("donations"));
            AdminPanelSnapshot after = Engine.GetAdminPanelSnapshot(0);
            Assert.AreEqual(before.DonationPaidTotal, after.DonationPaidTotal);
            Assert.AreEqual(before.DonationRevenueRub, after.DonationRevenueRub);
        }

        [Test]
        public void MultiStepNoOpInitialOnlyAndDuplicateRequestsDoNotRepeatConversions()
        {
            Chat();
            Engine.SetAdminSettings(Settings("increase", cap: 5));
            Execute("UPDATE users SET free_balance = 4, paid_balance = 0 WHERE twitch_user_id = '100';");
            long initialOnlyLedger = Count("ledger");

            AdminSettingsResult initialOnly = Engine.SetAdminSettings(Settings("initial-only", cap: 5, initialFree: 1, initialPaid: 8));
            Assert.AreEqual(4, User(initialOnly, "100").FreeBalance);
            Assert.AreEqual(0, User(initialOnly, "100").PaidBalance);
            Assert.AreEqual(initialOnlyLedger, Count("ledger"));

            AdminSettingsResult decreased = Engine.SetAdminSettings(Settings("decrease", cap: 3, initialFree: 1, initialPaid: 8, dailyGrant: 4));
            Assert.AreEqual(3, User(decreased, "100").FreeBalance);
            Assert.AreEqual(1, User(decreased, "100").PaidBalance);
            AdminSettingsResult duplicate = Engine.SetAdminSettings(Settings("decrease", cap: 1, initialFree: 0, initialPaid: 0));
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(3, duplicate.DailyCap);
            Assert.AreEqual(1, duplicate.InitialFree);
            Assert.AreEqual(8, duplicate.InitialPaid);
            Assert.AreEqual(4, duplicate.DailyGrant);
            Assert.AreEqual(4, Engine.GetAdminPanelSnapshot(0).DailyGrant);
            Assert.AreEqual(3, User(duplicate, "100").FreeBalance);
            Assert.AreEqual(1, User(duplicate, "100").PaidBalance);

            AdminSettingsResult decreasedAgain = Engine.SetAdminSettings(Settings("decrease-again", cap: 2, initialFree: 1, initialPaid: 8));
            Assert.AreEqual(2, User(decreasedAgain, "100").FreeBalance);
            Assert.AreEqual(2, User(decreasedAgain, "100").PaidBalance);
            Assert.AreEqual(2, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE reason = 'daily-cap-decrease';")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM processed_events WHERE event_type = 'admin-panel-settings' AND event_key = 'decrease';")));
        }

        [TestCase(0, 50, 3, 3, 3)]
        [TestCase(3, 0, 3, 3, 3)]
        [TestCase(3, 50, 0, 0, 3)]
        [TestCase(3, 50, 3, -1, 3)]
        [TestCase(3, 50, 3, 3, -1)]
        [TestCase(3, 50, 2, 3, 3)]
        public void InvalidSettingsAreRejectedWithoutAnyMutation(int x, int y, int cap, int initialFree, int initialPaid)
        {
            Chat();
            Engine.SetAdminSettings(Settings("valid-before-invalid", x: 4, y: 40, cap: 4, initialFree: 2, initialPaid: 5));
            long processed = Count("processed_events");
            long ledger = Count("ledger");

            Assert.Catch<ArgumentException>(() => Engine.SetAdminSettings(Settings("invalid", x, y, cap, initialFree, initialPaid)));

            AdminPanelSnapshot snapshot = Engine.GetAdminPanelSnapshot(0);
            Assert.AreEqual(4, snapshot.PaidTipsPerUnit);
            Assert.AreEqual(40, snapshot.DonationUnitRub);
            Assert.AreEqual(4, snapshot.DailyCap);
            Assert.AreEqual(2, snapshot.InitialFree);
            Assert.AreEqual(5, snapshot.InitialPaid);
            Assert.AreEqual(processed, Count("processed_events"));
            Assert.AreEqual(ledger, Count("ledger"));
        }

        [Test]
        public void PaidOverflowPreflightRollsBackSettingsUsersLedgerAndProcessedEvent()
        {
            Chat();
            Engine.SetAdminSettings(Settings("overflow-old", cap: 5, dailyGrant: 2));
            Execute("UPDATE users SET free_balance = 4, paid_balance = $max WHERE twitch_user_id = '100';",
                new SQLiteParameter("$max", long.MaxValue));
            long processed = Count("processed_events");

            Assert.Throws<OverflowException>(() => Engine.SetAdminSettings(Settings("overflow", cap: 3, dailyGrant: 4)));

            Assert.AreEqual(5, Engine.GetAdminPanelSnapshot(0).DailyCap);
            Assert.AreEqual(2, Engine.GetAdminPanelSnapshot(0).DailyGrant);
            Assert.AreEqual(4, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(long.MaxValue, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(processed, Count("processed_events"));
            Assert.AreEqual(0, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE reason = 'daily-cap-decrease';")));
        }

        [Test]
        public void SqlFailureDuringConversionRollsBackEveryPartOfTheOperation()
        {
            Chat();
            Engine.SetAdminSettings(Settings("failure-old", cap: 5, dailyGrant: 2));
            Execute("UPDATE users SET free_balance = 4, paid_balance = 0 WHERE twitch_user_id = '100';");
            Execute(@"CREATE TRIGGER reject_cap_conversion BEFORE INSERT ON ledger
WHEN NEW.reason = 'daily-cap-decrease' BEGIN SELECT RAISE(ABORT, 'injected conversion failure'); END;");
            long processed = Count("processed_events");

            Assert.Throws<SQLiteException>(() => Engine.SetAdminSettings(Settings("failure", cap: 3, dailyGrant: 4)));

            Assert.AreEqual(5, Engine.GetAdminPanelSnapshot(0).DailyCap);
            Assert.AreEqual(2, Engine.GetAdminPanelSnapshot(0).DailyGrant);
            Assert.AreEqual(4, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(0, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(processed, Count("processed_events"));
            Assert.AreEqual(1, Count("ledger"));
        }

        [Test]
        public void ConcurrentSameRequestIdConvertsExactlyOnce()
        {
            Chat();
            Engine.SetAdminSettings(Settings("concurrent-old", cap: 5));
            Execute("UPDATE users SET free_balance = 4, paid_balance = 0 WHERE twitch_user_id = '100';");
            TipBotEngine[] engines = Enumerable.Range(0, 6).Select(_ => CreateEngine()).ToArray();
            var results = new AdminSettingsResult[18];

            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = engines.Length }, i =>
            {
                results[i] = engines[i % engines.Length].SetAdminSettings(Settings("concurrent-settings", cap: 3, dailyGrant: 2));
            });

            Assert.AreEqual(1, results.Count(result => !result.IsDuplicate));
            Assert.IsTrue(results.All(result => result.DailyCap == 3 && result.DailyGrant == 2 && User(result, "100").FreeBalance == 3 && User(result, "100").PaidBalance == 1));
            Assert.AreEqual(3, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(1, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE reason = 'daily-cap-decrease';")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM processed_events WHERE event_type = 'admin-panel-settings' AND event_key = 'concurrent-settings';")));
        }

        [Test]
        public void ConcurrentSpendDonationGrantNewUserAndSettingsDoNotLoseUpdates()
        {
            Chat("100");
            TipBotEngine[] engines = Enumerable.Range(0, 5).Select(_ => CreateEngine()).ToArray();

            Parallel.Invoke(
                () => engines[0].ConsumeTip(new TipRequest { EventId = "mixed-tip", TwitchUserId = "100" }),
                () => engines[1].ProcessDonation(new DonationRequest { DonationAlertsId = "mixed-donation", DonorName = "user100", AmountRub = 50, Message = "тип" }),
                () => engines[2].AdminGrant(new AdminGrantRequest { EventId = "mixed-grant", TargetName = "user100", Amount = 2 }),
                () => engines[3].EnsureUserAndDailyGrant(new EnsureUserRequest { TwitchUserId = "200", Login = "user200", DisplayName = "User200", IsLive = true }),
                () => engines[4].SetAdminSettings(Settings("mixed-settings", cap: 2, initialFree: 1, initialPaid: 4)));

            BalanceResult original = Engine.GetBalances("100");
            BalanceResult created = Engine.GetBalances("200");
            Assert.AreEqual(10, original.FreeBalance + original.PaidBalance);
            Assert.LessOrEqual(original.FreeBalance, 2);
            Assert.AreEqual(2, original.DailyCap);
            Assert.IsTrue(created.Exists);
            Assert.AreEqual(2, created.DailyCap);
            Assert.LessOrEqual(created.FreeBalance, 2);
            Assert.IsTrue(created.FreeBalance + created.PaidBalance == 5 || created.FreeBalance + created.PaidBalance == 6);
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE twitch_user_id = '200' AND reason = 'initial';")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM daily_grants WHERE twitch_user_id = '200' AND grant_type = 'initial';")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'donation' AND event_key = 'mixed-donation';")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-grant' AND event_key = 'mixed-grant';")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'tip' AND event_key = 'mixed-tip';")));
        }

        [Test]
        public void BalanceAndAdminGrantExposeCurrentCapIncludingDuplicatesAndUnknownUsers()
        {
            Chat();
            Engine.SetAdminSettings(Settings(cap: 6, initialFree: 2));
            AdminGrantResult granted = Engine.AdminGrant(new AdminGrantRequest { EventId = "cap-grant", TargetName = "user100", Amount = 1 });
            Engine.SetAdminSettings(Settings(cap: 7, initialFree: 2));
            AdminGrantResult duplicate = Engine.AdminGrant(new AdminGrantRequest { EventId = "cap-grant", TargetName = "ignored", Amount = 100 });
            AdminGrantResult unknown = Engine.AdminGrant(new AdminGrantRequest { EventId = "cap-unknown", TargetName = "nobody", Amount = 1 });

            Assert.AreEqual(6, granted.DailyCap);
            Assert.AreEqual(7, duplicate.DailyCap);
            Assert.AreEqual(7, unknown.DailyCap);
            Assert.AreEqual(7, Engine.GetBalances("100").DailyCap);
        }

        [TestCase("daily_cap", "0")]
        [TestCase("daily_cap", "-1")]
        [TestCase("daily_cap", "abc")]
        [TestCase("daily_cap", "2147483648")]
        [TestCase("daily_cap", " 3")]
        [TestCase("initial_free", "-1")]
        [TestCase("initial_paid", "2147483648")]
        [TestCase("daily_grant", "-1")]
        [TestCase("daily_grant", "abc")]
        [TestCase("daily_grant", "2147483648")]
        [TestCase("daily_grant", " 1")]
        [TestCase("daily_grant", "1.0")]
        public void InvalidStoredDailySettingsFailClosed(string key, string value)
        {
            Execute("INSERT INTO app_state(key, value, updated_utc) VALUES ($key, $value, 'now');",
                new SQLiteParameter("$key", key), new SQLiteParameter("$value", value));

            Assert.Throws<InvalidOperationException>(() => Chat());
            Assert.AreEqual(0, Count("users"));
        }

        [Test]
        public void StoredInitialFreeAboveCapFailsClosed()
        {
            Execute("INSERT INTO app_state(key, value, updated_utc) VALUES ('initial_free', '4', 'now');");
            Assert.Throws<InvalidOperationException>(() => Chat());
            Assert.AreEqual(0, Count("users"));
        }
    }
}
