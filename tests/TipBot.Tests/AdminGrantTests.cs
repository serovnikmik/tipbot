using System;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class AdminGrantTests : TestBase
    {
        private AdminGrantResult Grant(string eventId, string target = "user100", int amount = 5)
        {
            return Engine.AdminGrant(new AdminGrantRequest
            {
                EventId = eventId,
                TargetName = target,
                Amount = amount
            });
        }

        [Test]
        public void SuccessfulGrantAddsPaidTypesAndLedgerWithoutOutbox()
        {
            Chat();
            AdminGrantResult result = Grant("admin-success", amount: 25);

            Assert.AreEqual(AdminGrantOutcome.Success, result.Outcome);
            Assert.IsFalse(result.IsDuplicate);
            Assert.AreEqual("100", result.TwitchUserId);
            Assert.AreEqual("User100", result.TargetDisplayName);
            Assert.AreEqual(28, result.PaidBalance);
            Assert.AreEqual(3, result.FreeBalance);
            Assert.AreEqual(0, Count("outbox"));
            Assert.AreEqual(2, Count("ledger"));
            Assert.AreEqual("admin-grant", Scalar(
                "SELECT reason FROM ledger WHERE event_type = 'admin-grant' AND event_key = 'admin-success';"));
            Assert.AreEqual(0, Convert.ToInt64(Scalar(
                "SELECT free_delta FROM ledger WHERE event_type = 'admin-grant';")));
            Assert.AreEqual(25, Convert.ToInt64(Scalar(
                "SELECT paid_delta FROM ledger WHERE event_type = 'admin-grant';")));
        }

        [Test]
        public void GrantDoesNotConsumeOrInitializeFreeBalance()
        {
            Chat();
            Grant("admin-paid-only", amount: 7);
            BalanceResult balance = Engine.GetBalances("100");
            Assert.AreEqual(3, balance.FreeBalance);
            Assert.AreEqual(10, balance.PaidBalance);
            Assert.AreEqual(1, Count("daily_grants"));
        }

        [Test]
        public void UnknownTargetIsNotCreatedAndReceivesNothing()
        {
            AdminGrantResult result = Grant("admin-unknown", "lurker", 10);
            Assert.AreEqual(AdminGrantOutcome.UnknownUser, result.Outcome);
            Assert.AreEqual(0, result.PaidBalance);
            Assert.AreEqual(0, Count("users"));
            Assert.AreEqual(0, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
            Assert.AreEqual(1, Count("processed_events"));
        }

        [TestCase(0)]
        [TestCase(-1)]
        [TestCase(1000001)]
        public void InvalidAmountIsRejectedBeforeDatabaseMutation(int amount)
        {
            Chat();
            Assert.Throws<ArgumentOutOfRangeException>(() => Grant("admin-invalid-" + amount, amount: amount));
            Assert.AreEqual(3, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(1, Count("processed_events"));
            Assert.AreEqual(1, Count("ledger"));
        }

        [Test]
        public void DuplicateMessageReturnsOriginalResultWithoutSecondGrant()
        {
            Chat();
            AdminGrantResult first = Grant("admin-duplicate", amount: 9);
            AdminGrantResult duplicate = Grant("admin-duplicate", "other", 1000);

            Assert.IsFalse(first.IsDuplicate);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(AdminGrantOutcome.Success, duplicate.Outcome);
            Assert.AreEqual(9, duplicate.Amount);
            Assert.AreEqual(12, duplicate.PaidBalance);
            Assert.AreEqual(12, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(2, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void GrantedBalanceSurvivesEngineRestart()
        {
            Chat(login: "Persistent", displayName: "Persistent");
            Grant("admin-persistent", "persistent", 123);
            Engine = CreateEngine();

            BalanceResult balance = Engine.GetBalances("100");
            Assert.AreEqual(3, balance.FreeBalance);
            Assert.AreEqual(126, balance.PaidBalance);
            AdminGrantResult duplicate = Grant("admin-persistent", "PERSISTENT", 123);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(126, Engine.GetBalances("100").PaidBalance);
        }

        [TestCase("sOmEnIcK")]
        [TestCase("LOCALIZEDNAME")]
        public void TargetLookupUsesExactCaseNormalizedLoginOrDisplayName(string target)
        {
            Chat(login: "SomeNick", displayName: "LocalizedName");
            AdminGrantResult result = Grant("admin-case-" + target, target, 4);
            Assert.AreEqual(AdminGrantOutcome.Success, result.Outcome);
            Assert.AreEqual(7, result.PaidBalance);
        }

        [Test]
        public void AmbiguousNormalizedNameFailsClosed()
        {
            Chat("100", login: "first", displayName: "shared");
            Chat("200", login: "shared", displayName: "second");
            AdminGrantResult result = Grant("admin-ambiguous", "SHARED", 10);
            Assert.AreEqual(AdminGrantOutcome.AmbiguousUser, result.Outcome);
            Assert.AreEqual(3, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(3, Engine.GetBalances("200").PaidBalance);
            Assert.AreEqual(2, Count("ledger"));
        }

        [Test]
        public void ConcurrentIndependentGrantsAreNotLost()
        {
            Chat();
            TipBotEngine[] engines = Enumerable.Range(0, 6).Select(_ => CreateEngine()).ToArray();
            var results = new AdminGrantResult[24];
            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = engines.Length }, i =>
            {
                results[i] = engines[i % engines.Length].AdminGrant(new AdminGrantRequest
                {
                    EventId = "admin-concurrent-" + i,
                    TargetName = "USER100",
                    Amount = 3
                });
            });

            Assert.IsTrue(results.All(r => r.Outcome == AdminGrantOutcome.Success && !r.IsDuplicate));
            Assert.AreEqual(75, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(25, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
        }
    }
}
