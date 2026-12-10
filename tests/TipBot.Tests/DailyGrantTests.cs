using System;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class DailyGrantTests : TestBase
    {
        [Test]
        public void NewUserGetsExactlyThreeFreeAndThreePaidWithOneInitialLedgerRow()
        {
            ChatResult first = Chat();
            ChatResult second = Chat();

            Assert.AreEqual(ChatOutcome.Created, first.Outcome);
            Assert.AreEqual(3, first.FreeGranted);
            Assert.AreEqual(3, first.FreeBalance);
            Assert.AreEqual(3, first.PaidBalance);
            Assert.AreEqual(ChatOutcome.AlreadyProcessed, second.Outcome);
            Assert.AreEqual(0, second.FreeGranted);
            Assert.AreEqual(3, second.FreeBalance);
            Assert.AreEqual(3, second.PaidBalance);
            Assert.AreEqual(1, Count("daily_grants"));
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(3, Convert.ToInt64(Scalar("SELECT free_granted FROM daily_grants WHERE grant_type = 'initial';")));
            Assert.AreEqual(3, Convert.ToInt64(Scalar("SELECT free_delta FROM ledger WHERE reason = 'initial';")));
            Assert.AreEqual(3, Convert.ToInt64(Scalar("SELECT paid_delta FROM ledger WHERE reason = 'initial';")));
        }

        [Test]
        public void NewOfflineUserStillGetsOnlyInitialTips()
        {
            ChatResult result = Chat(isLive: false);
            Assert.AreEqual(ChatOutcome.Created, result.Outcome);
            Assert.AreEqual(3, result.FreeBalance);
            Assert.AreEqual(3, result.PaidBalance);
            Assert.AreEqual(1, Count("daily_grants"));
            Assert.AreEqual(1, Count("ledger"));
        }

        [Test]
        public void DailyGrantStopsAtCapAndRecordsCapDay()
        {
            Chat();
            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            ChatResult capped = Chat();
            ChatResult repeated = Chat();
            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            ChatResult cappedAgain = Chat();

            Assert.AreEqual(ChatOutcome.DailyCapReached, capped.Outcome);
            Assert.AreEqual(0, capped.FreeGranted);
            Assert.AreEqual(3, capped.FreeBalance);
            Assert.AreEqual(ChatOutcome.AlreadyProcessed, repeated.Outcome);
            Assert.AreEqual(ChatOutcome.DailyCapReached, cappedAgain.Outcome);
            Assert.AreEqual(3, cappedAgain.FreeBalance);
            Assert.AreEqual(3, Count("daily_grants"));
            Assert.AreEqual(1, Count("ledger"));
        }

        [Test]
        public void OfflineMessageDoesNotConsumeDailyDate()
        {
            Chat();
            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            ChatResult offline = Chat(isLive: false);
            Assert.AreEqual(ChatOutcome.Offline, offline.Outcome);
            Assert.AreEqual(3, offline.FreeBalance);
            Assert.AreEqual(1, Count("daily_grants"));

            ChatResult online = Chat();
            Assert.AreEqual(ChatOutcome.DailyCapReached, online.Outcome);
            Assert.AreEqual(0, online.FreeGranted);
            Assert.AreEqual(3, online.FreeBalance);
            Assert.AreEqual(2, Count("daily_grants"));
            Assert.AreEqual(1, Count("ledger"));
        }

        [Test]
        public void LocalMidnightControlsGrantEvenWhenUtcDateHasNotChanged()
        {
            var zone = TimeZoneInfo.CreateCustomTimeZone("test+3", TimeSpan.FromHours(3), "test+3", "test+3");
            Engine = CreateEngine(timeZone: zone);
            ChatResult first = Chat();
            Assert.AreEqual("2026-01-01", first.LocalDate);

            Clock.UtcNow = Clock.UtcNow.AddHours(1);
            ChatResult second = Chat();

            Assert.AreEqual("2026-01-02", second.LocalDate);
            Assert.AreEqual(ChatOutcome.DailyCapReached, second.Outcome);
            Assert.AreEqual(3, second.FreeBalance);
            Assert.AreEqual(new DateTime(2026, 1, 1), Clock.UtcNow.UtcDateTime.Date);
        }

        [Test]
        public void EnsureWithoutMessageEventIsNaturallyIdempotent()
        {
            var request = new EnsureUserRequest { TwitchUserId = "100", Login = "user100", DisplayName = "User100", IsLive = true };
            Engine.EnsureUserAndDailyGrant(request);
            Engine.EnsureUserAndDailyGrant(request);
            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            Engine.EnsureUserAndDailyGrant(request);
            Engine.EnsureUserAndDailyGrant(request);

            Assert.AreEqual(3, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(3, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(2, Count("daily_grants"));
            Assert.AreEqual(1, Count("ledger"));
        }

        [Test]
        public void BalancesPersistAcrossEngineInstances()
        {
            Chat();
            Donate("da-persist", 99);
            Tip("tip-persist");

            TipBotEngine reopened = CreateEngine();
            BalanceResult balance = reopened.GetBalances("100");

            Assert.IsTrue(balance.Exists);
            Assert.AreEqual(2, balance.FreeBalance);
            Assert.AreEqual(6, balance.PaidBalance);
            Assert.AreEqual(1, Count("outbox"));
        }
    }
}
