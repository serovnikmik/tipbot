using System;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class AdminAbsoluteBalanceTests : TestBase
    {
        private static string RequestId()
        {
            return Guid.NewGuid().ToString("D");
        }

        private AdminPaidAdjustmentResult SetPaid(string requestId, long value)
        {
            return Engine.AdjustPaidBalance(new AdminPaidAdjustmentRequest
            {
                RequestId = requestId,
                TwitchUserId = "100",
                Value = value
            });
        }

        private AdminDailyAdjustmentResult SetDaily(string requestId, long value)
        {
            return Engine.AdjustDailyBalance(new AdminDailyAdjustmentRequest
            {
                RequestId = requestId,
                TwitchUserId = "100",
                Value = value
            });
        }

        [Test]
        public void PaidAbsoluteSetSupportsInt64MaximumNoOpDuplicateAndRestore()
        {
            Chat();
            long initialLedger = Count("ledger");
            string requestId = RequestId();

            AdminPaidAdjustmentResult maximum = SetPaid(requestId, long.MaxValue);
            Assert.AreEqual(AdminPaidAdjustmentOutcome.Success, maximum.Outcome);
            Assert.AreEqual(long.MaxValue, maximum.PaidBalance);
            Assert.AreEqual(3, maximum.FreeBalance);
            Assert.AreEqual(long.MaxValue - 3,
                Convert.ToInt64(Scalar("SELECT paid_delta FROM ledger WHERE event_type = 'admin-panel-adjust' AND event_key = $id;",
                    new System.Data.SQLite.SQLiteParameter("$id", requestId))));

            SetPaid(RequestId(), long.MaxValue);
            Assert.AreEqual(initialLedger + 1, Count("ledger"));
            Engine = CreateEngine();
            AdminPaidAdjustmentResult duplicate = SetPaid(requestId, 0);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(long.MaxValue, duplicate.PaidBalance);
            Assert.AreEqual(long.MaxValue, Engine.GetBalances("100").PaidBalance);

            AdminPaidAdjustmentResult zero = SetPaid(RequestId(), 0);
            Assert.AreEqual(0, zero.PaidBalance);
            Assert.AreEqual(0, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(initialLedger + 2, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
            Assert.Throws<ArgumentOutOfRangeException>(() => SetPaid(RequestId(), -1));
            Assert.Throws<ArgumentException>(() => Engine.AdjustPaidBalance(new AdminPaidAdjustmentRequest
            {
                RequestId = RequestId(), TwitchUserId = "100", Delta = 1, Value = 2
            }));
        }

        [Test]
        public void DailyAbsoluteSetUsesRuntimeCapAndSkipsZeroDeltaLedger()
        {
            Engine.SetAdminSettings(new AdminSettingsRequest
            {
                RequestId = RequestId(), PaidTipsPerUnit = 3, DonationUnitRub = 50,
                DailyCap = 3, InitialFree = 1, InitialPaid = 3, DailyGrant = 1
            });
            Chat();
            string maximumId = RequestId();
            AdminDailyAdjustmentResult maximum = SetDaily(maximumId, 3);
            Assert.AreEqual(AdminDailyAdjustmentOutcome.Success, maximum.Outcome);
            Assert.AreEqual(3, maximum.FreeBalance);
            Assert.AreEqual(2, Count("ledger"));

            SetDaily(RequestId(), 3);
            Assert.AreEqual(2, Count("ledger"));
            Engine = CreateEngine();
            AdminDailyAdjustmentResult duplicate = SetDaily(maximumId.ToUpperInvariant(), 0);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(3, duplicate.FreeBalance);

            AdminDailyAdjustmentResult zero = SetDaily(RequestId(), 0);
            Assert.AreEqual(0, zero.FreeBalance);
            Assert.AreEqual(3, zero.PaidBalance);
            Assert.AreEqual(-3, Convert.ToInt64(Scalar("SELECT free_delta FROM ledger WHERE event_type = 'admin-panel-daily' ORDER BY ledger_id DESC LIMIT 1;")));
            AdminDailyAdjustmentResult capped = SetDaily(RequestId(), 4);
            Assert.AreEqual(AdminDailyAdjustmentOutcome.CapReached, capped.Outcome);
            Assert.AreEqual(0, capped.FreeBalance);
            Assert.AreEqual(0, Engine.GetBalances("100").FreeBalance);
            Assert.Throws<ArgumentOutOfRangeException>(() => SetDaily(RequestId(), -1));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void ConcurrentAbsolutePaidDuplicatesApplyExactlyOnce()
        {
            Chat();
            TipBotEngine[] engines = Enumerable.Range(0, 4).Select(_ => CreateEngine()).ToArray();
            string requestId = RequestId();
            var results = new AdminPaidAdjustmentResult[16];

            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = engines.Length }, i =>
            {
                results[i] = engines[i % engines.Length].AdjustPaidBalance(new AdminPaidAdjustmentRequest
                {
                    RequestId = requestId,
                    TwitchUserId = "100",
                    Value = 42
                });
            });

            Assert.AreEqual(1, results.Count(result => !result.IsDuplicate));
            Assert.IsTrue(results.All(result => result.Outcome == AdminPaidAdjustmentOutcome.Success && result.PaidBalance == 42));
            Assert.AreEqual(42, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-panel-adjust';")));
            Assert.AreEqual(0, Count("outbox"));
        }
    }
}
