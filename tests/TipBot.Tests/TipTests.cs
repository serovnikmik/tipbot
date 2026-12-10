using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class TipTests : TestBase
    {
        [Test]
        public void TipSpendsFreeBeforePaidAndQueuesExactAlert()
        {
            Chat(displayName: "КрасивоеИмя");
            Donate("paid", 99, donor: "user100");

            TipResult free = Tip("tip-free");
            Tip("tip-free-2");
            Tip("tip-free-3");
            TipResult paid = Tip("tip-paid");

            Assert.AreEqual(TipOutcome.Success, free.Outcome);
            Assert.AreEqual(BalanceKind.Free, free.SpentBalance);
            Assert.AreEqual(2, free.FreeBalance);
            Assert.AreEqual(6, free.PaidBalance);
            Assert.AreEqual(BalanceKind.Paid, paid.SpentBalance);
            Assert.AreEqual(0, paid.FreeBalance);
            Assert.AreEqual(5, paid.PaidBalance);
            Assert.AreEqual("КрасивоеИмя типнул RAKIYANA", free.AlertText);
            Assert.AreEqual(free.AlertText, paid.AlertText);
            Assert.AreEqual(4, Count("outbox"));
        }

        [Test]
        public void NoBalanceCreatesNoOutboxAndDuplicateNoBalanceDoesNothing()
        {
            Chat();
            for (int i = 0; i < 6; i++) Tip("only-tip-" + i);
            TipResult empty = Tip("empty-tip");
            TipResult duplicate = Tip("empty-tip");

            Assert.AreEqual(TipOutcome.NoBalance, empty.Outcome);
            Assert.IsNull(empty.OutboxId);
            Assert.AreEqual(TipOutcome.NoBalance, duplicate.Outcome);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(6, Count("outbox"));
            Assert.AreEqual(7, Count("ledger"));
            Assert.AreEqual(0, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(0, Engine.GetBalances("100").PaidBalance);
        }

        [Test]
        public void UnknownUserCannotSpendOrCreateOutbox()
        {
            TipResult result = Tip("missing", "does-not-exist");
            Assert.AreEqual(TipOutcome.UserNotFound, result.Outcome);
            Assert.AreEqual(0, Count("outbox"));
            Assert.AreEqual(0, Count("users"));
        }

        [Test]
        public void DuplicateSuccessfulTipReturnsSameOutboxAndBalances()
        {
            Chat();
            TipResult first = Tip("same-tip-event");
            TipResult duplicate = Tip("same-tip-event");

            Assert.IsFalse(first.IsDuplicate);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(TipOutcome.Success, duplicate.Outcome);
            Assert.AreEqual(first.OutboxId, duplicate.OutboxId);
            Assert.AreEqual(first.AlertText, duplicate.AlertText);
            Assert.AreEqual(first.FreeBalance, duplicate.FreeBalance);
            Assert.AreEqual(2, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(1, Count("outbox"));
            Assert.AreEqual(2, Count("ledger"));
        }

        [Test]
        public void DuplicateChatEventDoesNotRepeatIdentityOrGrantWork()
        {
            var request = new ChatMessageRequest
            {
                EventId = "same-message", TwitchUserId = "100", Login = "user100", DisplayName = "User100", IsLive = true
            };
            ChatResult first = Engine.ProcessChatMessage(request);
            Clock.UtcNow = Clock.UtcNow.AddDays(1);
            ChatResult duplicate = Engine.ProcessChatMessage(request);

            Assert.AreEqual(ChatOutcome.Created, first.Outcome);
            Assert.AreEqual(ChatOutcome.Created, duplicate.Outcome);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(3, duplicate.FreeBalance);
            Assert.AreEqual(3, duplicate.PaidBalance);
            Assert.AreEqual(1, Count("daily_grants"));
            Assert.AreEqual(1, Count("ledger"));
        }

        [Test]
        public void BalancesForUnknownUserAreExplicit()
        {
            BalanceResult result = Engine.GetBalances("nobody");
            Assert.IsFalse(result.Exists);
            Assert.AreEqual(0, result.FreeBalance);
            Assert.AreEqual(0, result.PaidBalance);
        }
    }
}
