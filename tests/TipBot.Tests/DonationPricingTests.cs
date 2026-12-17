using System;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class DonationPricingTests : TestBase
    {
        private DonationResult Process(TipBotEngine engine, string id, decimal amount,
            string donor = "user100", string message = "тип")
        {
            return engine.ProcessDonation(new DonationRequest
            {
                DonationAlertsId = id,
                DonorName = donor,
                AmountRub = amount,
                Message = message
            });
        }

        [Test]
        public void DefaultPricingAndEmptyRevenueRemainUnchangedOnCurrentSchema()
        {
            DonationPricingInfo pricing = Engine.GetDonationPricing();
            AdminPanelSnapshot snapshot = Engine.GetAdminPanelSnapshot(0);

            Assert.AreEqual(3, pricing.PaidTipsPerUnit);
            Assert.AreEqual(50, pricing.DonationUnitRub);
            Assert.AreEqual(3, snapshot.PaidTipsPerUnit);
            Assert.AreEqual(50, snapshot.DonationUnitRub);
            Assert.AreEqual(3, snapshot.DailyCap);
            Assert.AreEqual(3, snapshot.InitialFree);
            Assert.AreEqual(3, snapshot.InitialPaid);
            Assert.AreEqual("0.00", snapshot.DonationRevenueRub);
            Assert.AreEqual(8, Convert.ToInt32(Scalar("PRAGMA user_version;")));
            Assert.AreEqual(8, Count("schema_migrations"));
            Assert.IsNull(Scalar("SELECT value FROM app_state WHERE key = 'paid_tips_per_unit';"));
            Assert.IsNull(Scalar("SELECT value FROM app_state WHERE key = 'donation_unit_rub';"));
        }

        [Test]
        public void MissingRuntimePricingFallsBackToEngineSettings()
        {
            var settings = new TipBotSettings { PaidTipsPerUnit = 7, DonationUnitRub = 70 };
            Engine = CreateEngine(settings);

            DonationPricingInfo pricing = Engine.GetDonationPricing();
            Assert.AreEqual(7, pricing.PaidTipsPerUnit);
            Assert.AreEqual(70, pricing.DonationUnitRub);
            Chat();
            Assert.AreEqual(7, Process(Engine, "settings-fallback", 70).PaidTipsCredited);
        }

        [Test]
        public void NewRateAppliesOnlyToFutureDonationsAndDuplicateKeepsOriginalCredit()
        {
            Chat();
            Assert.AreEqual(3, Process(Engine, "pricing-before", 50).PaidTipsCredited);

            Engine.SetDonationPricing(5, 25);
            DonationResult changed = Process(Engine, "pricing-changed", 99);
            Assert.AreEqual(15, changed.PaidTipsCredited);
            Assert.AreEqual(21, Engine.GetBalances("100").PaidBalance);

            Engine.SetDonationPricing(9, 100);
            DonationResult duplicate = Process(Engine, "pricing-changed", 999);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(15, duplicate.PaidTipsCredited);
            Assert.AreEqual(21, Engine.GetBalances("100").PaidBalance);

            DonationResult future = Process(Engine, "pricing-future", 199);
            Assert.AreEqual(9, future.PaidTipsCredited);
            Assert.AreEqual(30, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(3, Count("donations"));
            Assert.AreEqual(4, Count("processed_events"));
            Assert.AreEqual(4, Count("ledger"));
        }

        [Test]
        public void PricingPersistsAndIsSharedAcrossEngineInstances()
        {
            Chat();
            Engine.SetDonationPricing(4, 40);
            TipBotEngine other = CreateEngine();

            Assert.AreEqual(4, other.GetDonationPricing().PaidTipsPerUnit);
            Assert.AreEqual(40, other.GetDonationPricing().DonationUnitRub);
            Assert.AreEqual(4, Process(other, "pricing-other-engine", 79).PaidTipsCredited);
            Assert.AreEqual(7, Engine.GetBalances("100").PaidBalance);

            Engine = CreateEngine();
            AdminPanelSnapshot snapshot = Engine.GetAdminPanelSnapshot(0);
            Assert.AreEqual(4, snapshot.PaidTipsPerUnit);
            Assert.AreEqual(40, snapshot.DonationUnitRub);
            Assert.AreEqual(8, Process(Engine, "pricing-after-restart", 80).PaidTipsCredited);
            Assert.AreEqual(15, Engine.GetBalances("100").PaidBalance);
        }

        [TestCase(0, 50)]
        [TestCase(-1, 50)]
        [TestCase(3, 0)]
        [TestCase(3, -50)]
        public void InvalidPricingDoesNotPartiallyUpdateEitherValue(int paidTipsPerUnit, int donationUnitRub)
        {
            Engine.SetDonationPricing(5, 25);

            Assert.Throws<ArgumentOutOfRangeException>(() => Engine.SetDonationPricing(paidTipsPerUnit, donationUnitRub));

            DonationPricingInfo pricing = Engine.GetDonationPricing();
            Assert.AreEqual(5, pricing.PaidTipsPerUnit);
            Assert.AreEqual(25, pricing.DonationUnitRub);
            Assert.AreEqual("5", Scalar("SELECT value FROM app_state WHERE key = 'paid_tips_per_unit';"));
            Assert.AreEqual("25", Scalar("SELECT value FROM app_state WHERE key = 'donation_unit_rub';"));
            Assert.AreEqual(2, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM app_state WHERE key IN ('paid_tips_per_unit', 'donation_unit_rub');")));
        }

        [Test]
        public void RevenueUsesInvariantDecimalAndExcludesTestAndNonCreditedDonations()
        {
            Chat();
            Process(Engine, "revenue-a", 50.10m);
            Process(Engine, "revenue-b", 99.99m);
            Process(Engine, "revenue-test", 50.00m);
            Process(Engine, "revenue-below", 49.99m);
            Process(Engine, "revenue-keyword", 50.00m, message: "hello");
            Process(Engine, "revenue-unknown", 50.00m, donor: "nobody");

            AdminPanelSnapshot before = Engine.GetAdminPanelSnapshot(0);
            Assert.AreEqual("200.09", before.DonationRevenueRub);
            Assert.AreEqual("9", before.DonationPaidTotal);
            Assert.AreEqual(12, Engine.GetBalances("100").PaidBalance);

            Assert.IsTrue(Engine.MarkDonationTest("revenue-test"));
            AdminPanelSnapshot after = Engine.GetAdminPanelSnapshot(0);
            Assert.AreEqual("150.09", after.DonationRevenueRub);
            Assert.AreEqual("6", after.DonationPaidTotal);
            Assert.AreEqual(12, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(6, Count("donations"));
            Assert.AreEqual(4, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
        }
    }
}
