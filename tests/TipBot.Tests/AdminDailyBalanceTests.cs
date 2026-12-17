using System;
using System.Data.SQLite;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class AdminDailyBalanceTests : TestBase
    {
        private static string RequestId()
        {
            return Guid.NewGuid().ToString("D");
        }

        private AdminDailyAdjustmentResult Adjust(string requestId, int delta, string userId = "100")
        {
            return Engine.AdjustDailyBalance(new AdminDailyAdjustmentRequest
            {
                RequestId = requestId,
                TwitchUserId = userId,
                Delta = delta
            });
        }

        private static AdminSettingsRequest Settings(string requestId, int cap, int initialFree = 3, int initialPaid = 3)
        {
            return new AdminSettingsRequest
            {
                RequestId = requestId,
                PaidTipsPerUnit = 3,
                DonationUnitRub = 50,
                DailyCap = cap,
                InitialFree = initialFree,
                InitialPaid = initialPaid,
                DailyGrant = 1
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

        [Test]
        public void PlusAndMinusAdjustOnlyFreeWithCanonicalStateLedgerAndNoStatsOrOutboxChanges()
        {
            Engine.SetAdminSettings(Settings(RequestId(), 4));
            Chat();
            Donate("daily-donation", 50);
            Engine.SetAdminUserNote(new AdminUserNoteRequest { RequestId = RequestId(), TwitchUserId = "100", Note = "keep this note" });
            Engine.SetUserTipBlocked(new UserTipBlockRequest { RequestId = RequestId(), TwitchUserId = "100", Blocked = true });

            AdminDailyAdjustmentResult plus = Adjust(RequestId(), 1);
            AdminDailyAdjustmentResult minus = Adjust(RequestId(), -1);

            Assert.AreEqual(AdminDailyAdjustmentOutcome.Success, plus.Outcome);
            Assert.AreEqual("100", plus.TwitchUserId);
            Assert.AreEqual("user100", plus.Login);
            Assert.AreEqual("User100", plus.TargetDisplayName);
            Assert.AreEqual(4, plus.FreeBalance);
            Assert.AreEqual(6, plus.PaidBalance);
            Assert.AreEqual("keep this note", plus.Note);
            Assert.IsTrue(plus.TipBlocked);
            Assert.AreEqual(AdminDailyAdjustmentOutcome.Success, minus.Outcome);
            Assert.AreEqual(3, minus.FreeBalance);
            Assert.AreEqual(6, minus.PaidBalance);
            Assert.AreEqual("keep this note", minus.Note);
            Assert.IsTrue(minus.TipBlocked);
            Assert.AreEqual(2, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-panel-daily' AND reason = 'admin-panel-daily' AND paid_delta = 0;")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-panel-daily' AND free_delta = 1;")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-panel-daily' AND free_delta = -1;")));
            Assert.AreEqual(0, Count("outbox"));
            AdminPanelSnapshot snapshot = Engine.GetAdminPanelSnapshot(0);
            Assert.AreEqual("3", snapshot.DonationPaidTotal);
            Assert.AreEqual("50.00", snapshot.DonationRevenueRub);
            Assert.AreEqual(1, Count("donations"));
        }

        [Test]
        public void MinusAtZeroReturnsNoBalanceAndOriginalDuplicateDoesNotSpendLaterCredit()
        {
            Engine.SetAdminSettings(Settings(RequestId(), 3, initialFree: 0));
            Chat();
            string emptyId = RequestId();

            AdminDailyAdjustmentResult empty = Adjust(emptyId, -1);

            Assert.AreEqual(AdminDailyAdjustmentOutcome.NoBalance, empty.Outcome);
            Assert.AreEqual(0, empty.FreeBalance);
            Assert.AreEqual(3, empty.PaidBalance);
            Assert.AreEqual(0, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-panel-daily';")));
            Adjust(RequestId(), 1);
            AdminDailyAdjustmentResult duplicate = Adjust(emptyId.ToUpperInvariant(), 1, "200");
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(AdminDailyAdjustmentOutcome.NoBalance, duplicate.Outcome);
            Assert.AreEqual(0, duplicate.FreeBalance);
            Assert.AreEqual(1, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void PlusAtCapReturnsCapReachedAndChangedPayloadDuplicateReturnsOriginalAfterCapIncrease()
        {
            Chat();
            string cappedId = RequestId();

            AdminDailyAdjustmentResult capped = Adjust(cappedId, 1);
            Assert.AreEqual(AdminDailyAdjustmentOutcome.CapReached, capped.Outcome);
            Assert.AreEqual(3, capped.FreeBalance);
            Assert.AreEqual(3, capped.PaidBalance);
            Assert.AreEqual(1, Count("ledger"));

            Engine.SetAdminSettings(Settings(RequestId(), 5));
            AdminDailyAdjustmentResult duplicate = Adjust(cappedId, -1, "200");
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(AdminDailyAdjustmentOutcome.CapReached, duplicate.Outcome);
            Assert.AreEqual("100", duplicate.TwitchUserId);
            Assert.AreEqual(3, duplicate.FreeBalance);
            Assert.AreEqual(3, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void UnknownAdjustmentDoesNotCreateUserAndDuplicateStaysUnknown()
        {
            string unknownId = RequestId();

            AdminDailyAdjustmentResult unknown = Adjust(unknownId, 1, "999");
            AdminDailyAdjustmentResult duplicate = Adjust(unknownId, -1, "100");

            Assert.AreEqual(AdminDailyAdjustmentOutcome.UnknownUser, unknown.Outcome);
            Assert.AreEqual("999", unknown.TwitchUserId);
            Assert.AreEqual(0, unknown.FreeBalance);
            Assert.AreEqual(0, unknown.PaidBalance);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(AdminDailyAdjustmentOutcome.UnknownUser, duplicate.Outcome);
            Assert.AreEqual("999", duplicate.TwitchUserId);
            Assert.AreEqual(0, Count("users"));
            Assert.AreEqual(0, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
            Assert.AreEqual(1, Count("processed_events"));
        }

        [Test]
        public void SuccessfulDuplicateSurvivesRestartAndIgnoresChangedPayload()
        {
            Engine.SetAdminSettings(Settings(RequestId(), 4));
            Chat();
            string requestId = RequestId();
            AdminDailyAdjustmentResult first = Adjust(requestId, 1);
            Engine = CreateEngine();

            AdminDailyAdjustmentResult duplicate = Adjust(requestId.ToUpperInvariant(), -1, "200");

            Assert.IsFalse(first.IsDuplicate);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(AdminDailyAdjustmentOutcome.Success, duplicate.Outcome);
            Assert.AreEqual("100", duplicate.TwitchUserId);
            Assert.AreEqual(4, duplicate.FreeBalance);
            Assert.AreEqual(3, duplicate.PaidBalance);
            Assert.AreEqual(4, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(0, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM users WHERE twitch_user_id = '200';")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-panel-daily';")));
            Assert.AreEqual(0, Count("outbox"));
        }

        [TestCase(-2)]
        [TestCase(0)]
        [TestCase(2)]
        [TestCase(int.MaxValue)]
        public void InvalidDeltaIsRejectedBeforeMutation(int delta)
        {
            Chat();
            long processed = Count("processed_events");

            Assert.Throws<ArgumentOutOfRangeException>(() => Adjust(RequestId(), delta));

            Assert.AreEqual(3, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(3, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(processed, Count("processed_events"));
            Assert.AreEqual(0, Count("outbox"));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not-a-guid")]
        [TestCase("11111111-1111-1111-1111-11111111111")]
        [TestCase("{11111111-1111-1111-1111-111111111111}")]
        public void InvalidUuidIsRejectedBeforeMutation(string requestId)
        {
            Chat();
            long processed = Count("processed_events");

            Assert.Catch<ArgumentException>(() => Adjust(requestId, 1));

            Assert.AreEqual(3, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(processed, Count("processed_events"));
            Assert.AreEqual(0, Count("outbox"));
        }

        [TestCase("abc")]
        [TestCase("100x")]
        [TestCase(" 100 ")]
        public void NonNumericUserIdIsRejectedBeforeMutation(string userId)
        {
            Chat();
            long processed = Count("processed_events");

            Assert.Catch<ArgumentException>(() => Adjust(RequestId(), 1, userId));

            Assert.AreEqual(1, Count("users"));
            Assert.AreEqual(3, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(processed, Count("processed_events"));
        }

        [Test]
        public void ConcurrentDuplicateAdjustmentChangesFreeExactlyOnce()
        {
            Engine.SetAdminSettings(Settings(RequestId(), 3, initialFree: 0));
            Chat();
            TipBotEngine[] engines = Enumerable.Range(0, 6).Select(_ => CreateEngine()).ToArray();
            string requestId = RequestId();
            var results = new AdminDailyAdjustmentResult[24];

            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = engines.Length }, i =>
            {
                results[i] = engines[i % engines.Length].AdjustDailyBalance(new AdminDailyAdjustmentRequest
                {
                    RequestId = requestId,
                    TwitchUserId = "100",
                    Delta = 1
                });
            });

            Assert.IsTrue(results.All(result => result.Outcome == AdminDailyAdjustmentOutcome.Success));
            Assert.AreEqual(1, results.Count(result => !result.IsDuplicate));
            Assert.IsTrue(results.All(result => result.FreeBalance == 1 && result.PaidBalance == 3));
            Assert.AreEqual(1, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(3, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-panel-daily';")));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void ConcurrentIndependentIncrementsNeverExceedRuntimeCap()
        {
            Engine.SetAdminSettings(Settings(RequestId(), 3, initialFree: 0));
            Chat();
            TipBotEngine[] engines = Enumerable.Range(0, 6).Select(_ => CreateEngine()).ToArray();
            var results = new AdminDailyAdjustmentResult[18];

            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = engines.Length }, i =>
            {
                results[i] = engines[i % engines.Length].AdjustDailyBalance(new AdminDailyAdjustmentRequest
                {
                    RequestId = RequestId(),
                    TwitchUserId = "100",
                    Delta = 1
                });
            });

            Assert.AreEqual(3, results.Count(result => result.Outcome == AdminDailyAdjustmentOutcome.Success));
            Assert.AreEqual(15, results.Count(result => result.Outcome == AdminDailyAdjustmentOutcome.CapReached));
            Assert.AreEqual(3, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(3, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(3, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-panel-daily' AND free_delta = 1 AND paid_delta = 0;")));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void ConcurrentIndependentDecrementsNeverMakeFreeNegative()
        {
            Chat();
            TipBotEngine[] engines = Enumerable.Range(0, 6).Select(_ => CreateEngine()).ToArray();
            var results = new AdminDailyAdjustmentResult[18];

            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = engines.Length }, i =>
            {
                results[i] = engines[i % engines.Length].AdjustDailyBalance(new AdminDailyAdjustmentRequest
                {
                    RequestId = RequestId(),
                    TwitchUserId = "100",
                    Delta = -1
                });
            });

            Assert.AreEqual(3, results.Count(result => result.Outcome == AdminDailyAdjustmentOutcome.Success));
            Assert.AreEqual(15, results.Count(result => result.Outcome == AdminDailyAdjustmentOutcome.NoBalance));
            Assert.AreEqual(0, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(3, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(3, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-panel-daily' AND free_delta = -1 AND paid_delta = 0;")));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void DailyAdjustmentCapConversionAndPaidWriterAreSerializedWithoutLostUpdates()
        {
            Engine.SetAdminSettings(Settings(RequestId(), 5, initialFree: 4, initialPaid: 0));
            Chat();
            Engine.SetAdminUserNote(new AdminUserNoteRequest { RequestId = RequestId(), TwitchUserId = "100", Note = "preserved" });
            Engine.SetUserTipBlocked(new UserTipBlockRequest { RequestId = RequestId(), TwitchUserId = "100", Blocked = true });
            TipBotEngine[] engines = Enumerable.Range(0, 3).Select(_ => CreateEngine()).ToArray();
            AdminDailyAdjustmentResult daily = null;
            AdminPaidAdjustmentResult paid = null;
            AdminSettingsResult settings = null;

            Parallel.Invoke(
                () => daily = engines[0].AdjustDailyBalance(new AdminDailyAdjustmentRequest
                {
                    RequestId = RequestId(), TwitchUserId = "100", Delta = -1
                }),
                () => paid = engines[1].AdjustPaidBalance(new AdminPaidAdjustmentRequest
                {
                    RequestId = RequestId(), TwitchUserId = "100", Delta = 1
                }),
                () => settings = engines[2].SetAdminSettings(Settings(RequestId(), 2, initialFree: 1, initialPaid: 0)));

            Assert.AreEqual(AdminDailyAdjustmentOutcome.Success, daily.Outcome);
            Assert.AreEqual(AdminPaidAdjustmentOutcome.Success, paid.Outcome);
            Assert.AreEqual(2, settings.DailyCap);
            BalanceResult balance = Engine.GetBalances("100");
            Assert.AreEqual(2, balance.DailyCap);
            Assert.LessOrEqual(balance.FreeBalance, 2);
            Assert.GreaterOrEqual(balance.FreeBalance, 0);
            Assert.AreEqual(4, balance.FreeBalance + balance.PaidBalance);
            Assert.AreEqual(4 - balance.FreeBalance, balance.PaidBalance);
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-panel-daily' AND free_delta = -1 AND paid_delta = 0;")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-panel-adjust' AND free_delta = 0 AND paid_delta = 1;")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE reason = 'daily-cap-decrease';")));
            AdminUserEntry user = Engine.GetAdminPanelSnapshot(0).Users.Single();
            Assert.AreEqual("preserved", user.Note);
            Assert.IsTrue(user.TipBlocked);
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void RuntimeCapIncreaseAndDecreaseImmediatelyControlDailyAdjustment()
        {
            Chat();
            Assert.AreEqual(AdminDailyAdjustmentOutcome.CapReached, Adjust(RequestId(), 1).Outcome);

            Engine.SetAdminSettings(Settings(RequestId(), 4));
            Assert.AreEqual(AdminDailyAdjustmentOutcome.Success, Adjust(RequestId(), 1).Outcome);
            Assert.AreEqual(4, Engine.GetBalances("100").FreeBalance);

            Engine.SetAdminSettings(Settings(RequestId(), 3, initialFree: 1));
            Assert.AreEqual(3, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(4, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(AdminDailyAdjustmentOutcome.CapReached, Adjust(RequestId(), 1).Outcome);
            Assert.AreEqual(AdminDailyAdjustmentOutcome.Success, Adjust(RequestId(), -1).Outcome);
            Assert.AreEqual(2, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(4, Engine.GetBalances("100").PaidBalance);
        }
    }
}
