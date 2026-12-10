using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class ConcurrencyTests : TestBase
    {
        [Test]
        public void ConcurrentSpendsNeverGoNegativeOrOverdraw()
        {
            Chat();
            Donate("concurrent-funds", 300); // 18 paid plus 1 free = 19 available.
            TipBotEngine[] engines = Enumerable.Range(0, 8).Select(_ => CreateEngine()).ToArray();
            var results = new TipResult[40];

            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = engines.Length }, i =>
            {
                results[i] = engines[i % engines.Length].ConsumeTip(new TipRequest
                {
                    EventId = "concurrent-tip-" + i,
                    TwitchUserId = "100"
                });
            });

            Assert.AreEqual(24, results.Count(r => r.Outcome == TipOutcome.Success));
            Assert.AreEqual(16, results.Count(r => r.Outcome == TipOutcome.NoBalance));
            BalanceResult balance = Engine.GetBalances("100");
            Assert.AreEqual(0, balance.FreeBalance);
            Assert.AreEqual(0, balance.PaidBalance);
            Assert.AreEqual(24, Count("outbox"));
            Assert.AreEqual(26, Count("ledger")); // Initial, donation, and 24 spends.
        }

        [Test]
        public void ConcurrentDuplicateTipHasOneSpendAndOneOutboxRow()
        {
            Chat();
            TipBotEngine[] engines = Enumerable.Range(0, 6).Select(_ => CreateEngine()).ToArray();
            var results = new TipResult[18];

            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = engines.Length }, i =>
            {
                results[i] = engines[i % engines.Length].TipForTest("100", "one-event");
            });

            Assert.IsTrue(results.All(r => r.Outcome == TipOutcome.Success));
            Assert.AreEqual(1, results.Count(r => !r.IsDuplicate));
            Assert.AreEqual(1, results.Select(r => r.OutboxId).Distinct().Count());
            Assert.AreEqual(1, Count("outbox"));
            Assert.AreEqual(2, Count("ledger"));
            Assert.AreEqual(2, Engine.GetBalances("100").FreeBalance);
        }

        [Test]
        public void ConcurrentDuplicateDonationCreditsExactlyOnce()
        {
            Chat();
            TipBotEngine[] engines = Enumerable.Range(0, 6).Select(_ => CreateEngine()).ToArray();
            var results = new DonationResult[18];

            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = engines.Length }, i =>
            {
                results[i] = engines[i % engines.Length].ProcessDonation(new DonationRequest
                {
                    DonationAlertsId = "one-donation",
                    DonorName = "user100",
                    AmountRub = 99,
                    Message = "тип"
                });
            });

            Assert.IsTrue(results.All(r => r.Outcome == DonationOutcome.Credited));
            Assert.AreEqual(1, results.Count(r => !r.IsDuplicate));
            Assert.AreEqual(6, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(2, Count("ledger"));
            Assert.AreEqual(2, Count("processed_events"));
        }

        [Test]
        public void ConcurrentIndependentDonationsCreditEveryEvent()
        {
            Chat();
            TipBotEngine[] engines = Enumerable.Range(0, 8).Select(_ => CreateEngine()).ToArray();
            var results = new DonationResult[20];

            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = engines.Length }, i =>
            {
                results[i] = engines[i % engines.Length].ProcessDonation(new DonationRequest
                {
                    DonationAlertsId = "independent-donation-" + i,
                    DonorName = "user100",
                    AmountRub = 99,
                    Message = "типы"
                });
            });

            Assert.IsTrue(results.All(r => r.Outcome == DonationOutcome.Credited));
            Assert.AreEqual(63, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(21, Count("ledger"));
            Assert.AreEqual(21, Count("processed_events"));
        }
    }

    internal static class ConcurrencyTestExtensions
    {
        internal static TipResult TipForTest(this TipBotEngine engine, string userId, string eventId)
        {
            return engine.ConsumeTip(new TipRequest { TwitchUserId = userId, EventId = eventId });
        }
    }
}
