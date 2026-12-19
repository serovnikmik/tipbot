using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class BalanceTargetTests : TestBase
    {
        [Test]
        public void TargetBalanceFindsKnownUsersWithoutCreatingThem()
        {
            Chat("100");
            Chat("200", displayName: "Target");
            TipBotEngine.BalanceTargetResult known = Engine.GetBalancesByTarget("target");
            Assert.AreEqual(TipBotEngine.BalanceTargetOutcome.Success, known.Outcome);
            Assert.AreEqual("200", known.TwitchUserId);
            Assert.AreEqual(3, known.FreeBalance);
            Assert.AreEqual(3, known.PaidBalance);
            Assert.AreEqual(3, known.DailyCap);

            Assert.AreEqual(TipBotEngine.BalanceTargetOutcome.UnknownUser, Engine.GetBalancesByTarget("missing").Outcome);
            Assert.AreEqual(2, Engine.GetAdminPanelSnapshot(0).Users.Count);
        }

        [Test]
        public void AmbiguousTargetFailsClosedWithoutCreatingOrChangingUsers()
        {
            Chat("100", login: "same_one", displayName: "Двойной");
            Chat("200", login: "same_two", displayName: "Двойной");
            Assert.AreEqual(TipBotEngine.BalanceTargetOutcome.AmbiguousUser, Engine.GetBalancesByTarget("Двойной").Outcome);
            Assert.AreEqual(2, Engine.GetAdminPanelSnapshot(0).Users.Count);
        }
    }
}
