using System;
using System.Linq;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class OutboxTests : TestBase
    {
        private OutboxItem CreatePending(string eventId = "outbox-tip")
        {
            Chat();
            TipResult tip = Tip(eventId);
            return Engine.GetPendingOutbox().Single(item => item.OutboxId == tip.OutboxId.Value);
        }

        [Test]
        public void PendingClaimAcknowledgeLifecycleIsTokenProtected()
        {
            OutboxItem pending = CreatePending();
            Assert.AreEqual(OutboxStatus.Pending, pending.Status);
            Assert.AreEqual(0, pending.Attempts);
            Assert.AreEqual("User100 типнул RAKIYANA", pending.Payload);

            OutboxItem claimed = Engine.ClaimOutbox(new OutboxClaimRequest
            {
                Limit = 1,
                LeaseDuration = TimeSpan.FromMinutes(1)
            }).Items.Single();
            Assert.AreEqual(OutboxStatus.Claimed, claimed.Status);
            Assert.AreEqual(1, claimed.Attempts);
            Assert.AreEqual(0, Engine.GetPendingOutbox().Count);

            OutboxOperationResult wrong = Engine.AckOutbox(claimed.OutboxId, Guid.NewGuid());
            Assert.AreEqual(OutboxOperationStatus.ClaimMismatch, wrong.Status);
            Assert.IsFalse(wrong.Success);
            Assert.IsTrue(Engine.AckOutbox(claimed.OutboxId, claimed.ClaimToken.Value).Success);
            OutboxOperationResult repeated = Engine.AckOutbox(claimed.OutboxId, claimed.ClaimToken.Value);
            Assert.AreEqual(OutboxOperationStatus.AlreadyAcknowledged, repeated.Status);
            Assert.IsTrue(repeated.Success);
            Assert.AreEqual(0, Engine.ClaimOutbox(new OutboxClaimRequest()).Items.Count);
        }

        [Test]
        public void RetryDelayAndExplicitDeadLetterWorkWithoutWorkerThreads()
        {
            long id = CreatePending().OutboxId;
            OutboxItem first = Engine.ClaimOutbox(new OutboxClaimRequest()).Items.Single();
            OutboxOperationResult retry = Engine.RetryOutbox(id, first.ClaimToken.Value, "temporary", TimeSpan.FromMinutes(2));
            Assert.IsTrue(retry.Success);
            Assert.AreEqual(0, Engine.GetPendingOutbox().Count);
            Assert.AreEqual(0, Engine.ClaimOutbox(new OutboxClaimRequest()).Items.Count);

            Clock.UtcNow = Clock.UtcNow.AddMinutes(2);
            OutboxItem second = Engine.ClaimOutbox(new OutboxClaimRequest()).Items.Single();
            Assert.AreEqual(2, second.Attempts);
            Assert.AreEqual("temporary", second.LastError);

            Assert.IsTrue(Engine.DeadLetterOutbox(id, second.ClaimToken.Value, "permanent").Success);
            OutboxOperationResult repeated = Engine.DeadLetterOutbox(id, second.ClaimToken.Value, "permanent");
            Assert.AreEqual(OutboxOperationStatus.AlreadyDeadLettered, repeated.Status);
            Assert.IsTrue(repeated.Success);
            Assert.AreEqual(0, Engine.ClaimOutbox(new OutboxClaimRequest()).Items.Count);
        }

        [Test]
        public void ExpiredClaimCanBeReclaimedAfterProcessFailure()
        {
            long id = CreatePending().OutboxId;
            OutboxItem first = Engine.ClaimOutbox(new OutboxClaimRequest
            {
                LeaseDuration = TimeSpan.FromSeconds(30)
            }).Items.Single();
            Clock.UtcNow = Clock.UtcNow.AddSeconds(31);

            OutboxItem second = Engine.ClaimOutbox(new OutboxClaimRequest()).Items.Single();

            Assert.AreEqual(id, second.OutboxId);
            Assert.AreEqual(2, second.Attempts);
            Assert.AreNotEqual(first.ClaimToken, second.ClaimToken);
        }

        [Test]
        public void SingleItemClaimLeavesRemainingAttemptsUnchanged()
        {
            Chat();
            Donate("fund-two-outbox-tips", 100);
            Tip("first-outbox-tip");
            Tip("second-outbox-tip");

            OutboxItem claimed = Engine.ClaimOutbox(new OutboxClaimRequest
            {
                Limit = 1,
                LeaseDuration = TimeSpan.FromMinutes(1)
            }).Items.Single();

            Assert.AreEqual(1, claimed.Attempts);
            OutboxItem unsubmitted = Engine.GetPendingOutbox().Single();
            Assert.AreEqual(0, unsubmitted.Attempts);
            Assert.AreNotEqual(claimed.OutboxId, unsubmitted.OutboxId);
        }

        [Test]
        public void ClaimsAreAtomicAcrossEngineInstances()
        {
            long id = CreatePending().OutboxId;
            TipBotEngine other = CreateEngine();
            OutboxClaimResult first = Engine.ClaimOutbox(new OutboxClaimRequest { Limit = 10 });
            OutboxClaimResult second = other.ClaimOutbox(new OutboxClaimRequest { Limit = 10 });

            Assert.AreEqual(id, first.Items.Single().OutboxId);
            Assert.AreEqual(0, second.Items.Count);
        }
    }
}
