using System.Collections.Generic;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class DonationTests : TestBase
    {
        [Test]
        public void DonationAmountExamplesUseWholeUnitsOnly()
        {
            Chat();
            decimal[] amounts = { 49m, 99m, 149m, 150m };
            long[] credits = { 0, 3, 6, 9 };
            long[] totals = { 3, 6, 12, 21 };

            for (int i = 0; i < amounts.Length; i++)
            {
                DonationResult result = Donate("amount-" + i, amounts[i]);
                Assert.AreEqual(credits[i], result.PaidTipsCredited);
                Assert.AreEqual(totals[i], Engine.GetBalances("100").PaidBalance);
                Assert.AreEqual(credits[i] == 0 ? DonationOutcome.AmountBelowUnit : DonationOutcome.Credited, result.Outcome);
            }
        }

        [Test]
        public void FractionalRemainderIsDiscarded()
        {
            Chat();
            Assert.AreEqual(0, Donate("fraction-1", 49.99m).PaidTipsCredited);
            Assert.AreEqual(3, Donate("fraction-2", 99.99m).PaidTipsCredited);
            Assert.AreEqual(6, Donate("fraction-3", 149.99m).PaidTipsCredited);
        }

        [Test]
        public void ExactNormalizedLoginAndDisplayNameMatch()
        {
            Chat(login: "SomeNick", displayName: "LocalizedName");
            DonationResult login = Donate("exact-login", 50, "sOmEnIcK");
            DonationResult display = Donate("exact-display", 50, "LOCALIZEDNAME");

            Assert.AreEqual(DonationOutcome.Credited, login.Outcome);
            Assert.AreEqual(DonationOutcome.Credited, display.Outcome);
            Assert.AreEqual(9, Engine.GetBalances("100").PaidBalance);
        }

        [Test]
        public void UnicodeDisplayNameUsesCaseInsensitiveExactMatch()
        {
            Chat(login: "romanized", displayName: "Имя");
            DonationResult result = Donate("unicode-name", 99, "имя");
            Assert.AreEqual(DonationOutcome.Credited, result.Outcome);
            Assert.AreEqual(3, result.PaidTipsCredited);
        }

        [TestCase("user10")]
        [TestCase("user1000")]
        [TestCase("user100!")]
        [TestCase("unknown")]
        public void PartialOrUnknownNamesNeverReceiveCredit(string donor)
        {
            Chat();
            DonationResult result = Donate("unknown-" + donor, 150, donor);
            Assert.AreEqual(DonationOutcome.UnknownUser, result.Outcome);
            Assert.AreEqual(0, result.PaidTipsCredited);
            Assert.AreEqual(3, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(1, Count("users"));
            Assert.AreEqual(1, Count("ledger")); // Only the initial ledger entry exists.
        }

        [TestCase("тип", true)]
        [TestCase("ТИПЫ", true)]
        [TestCase("типов", true)]
        [TestCase("слово\tтип\nслово", true)]
        [TestCase("типография", false)]
        [TestCase("тип!", false)]
        [TestCase("(тип)", false)]
        [TestCase("протиповый", false)]
        public void KeywordsAreWhitespaceTokensNotSubstringsOrPunctuation(string message, bool accepted)
        {
            Chat();
            DonationResult result = Donate("keyword-" + message.GetHashCode(), 50, message: message);
            Assert.AreEqual(accepted ? DonationOutcome.Credited : DonationOutcome.KeywordNotFound, result.Outcome);
            Assert.AreEqual(accepted ? 6 : 3, Engine.GetBalances("100").PaidBalance);
        }

        [Test]
        public void KeywordListExtendsThroughConfiguration()
        {
            var settings = new TipBotSettings();
            settings.Keywords = new List<string> { "тип", "клац" };
            Engine = CreateEngine(settings);
            Chat();

            Assert.AreEqual(DonationOutcome.Credited, Donate("extended", 50, message: "КЛАЦ").Outcome);
            Assert.AreEqual(DonationOutcome.KeywordNotFound, Donate("removed", 50, message: "типы").Outcome);
        }

        [Test]
        public void DuplicateDonationReturnsOriginalOutcomeWithoutMoreCredit()
        {
            Chat();
            DonationResult first = Donate("same-da-id", 99);
            DonationResult duplicate = Donate("same-da-id", 150);

            Assert.IsFalse(first.IsDuplicate);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(DonationOutcome.Credited, duplicate.Outcome);
            Assert.AreEqual(3, duplicate.PaidTipsCredited);
            Assert.AreEqual(6, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(2, Count("ledger"));
            Assert.AreEqual(2, Count("processed_events")); // Chat plus donation.
        }

        [Test]
        public void DuplicateUnknownDonationStaysUnknownAfterUserAppears()
        {
            DonationResult first = Donate("unknown-first", 99, "later");
            Chat(login: "later", displayName: "later");
            DonationResult duplicate = Donate("unknown-first", 99, "later");

            Assert.AreEqual(DonationOutcome.UnknownUser, first.Outcome);
            Assert.AreEqual(DonationOutcome.UnknownUser, duplicate.Outcome);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(3, Engine.GetBalances("100").PaidBalance);
        }
    }
}
