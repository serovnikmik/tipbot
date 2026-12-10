using System;
using System.Linq;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class DonationJournalTests : TestBase
    {
        private DonationResult Process(string id, decimal amount, string donor, string message, string createdUtc = null)
        {
            return Engine.ProcessDonation(new DonationRequest
            {
                DonationAlertsId = id,
                DonorName = donor,
                AmountRub = amount,
                Message = message,
                CreatedUtc = createdUtc
            });
        }

        [Test]
        public void AllOutcomesAreJournaledWithInvariantFieldsAndLatestFirstSnapshot()
        {
            Chat("100", displayName: "shared");
            Chat("200", login: "shared", displayName: "User200");

            DonationResult credited = Process("journal-credited", 99.50m, "user100", "тип hello",
                "2025-12-31T23:30:00Z");
            Clock.UtcNow = Clock.UtcNow.AddSeconds(1);
            DonationResult below = Process("journal-below", 49, "user100", "тип");
            Clock.UtcNow = Clock.UtcNow.AddSeconds(1);
            DonationResult keyword = Process("journal-keyword", 50, "user100", "hello");
            Clock.UtcNow = Clock.UtcNow.AddSeconds(1);
            DonationResult unknown = Process("journal-unknown", 50, "nobody", "тип");
            Clock.UtcNow = Clock.UtcNow.AddSeconds(1);
            DonationResult ambiguous = Process("journal-ambiguous", 50, "SHARED", "тип");

            Assert.AreEqual(DonationOutcome.Credited, credited.Outcome);
            Assert.AreEqual(DonationOutcome.AmountBelowUnit, below.Outcome);
            Assert.AreEqual(DonationOutcome.KeywordNotFound, keyword.Outcome);
            Assert.AreEqual(DonationOutcome.UnknownUser, unknown.Outcome);
            Assert.AreEqual(DonationOutcome.AmbiguousUser, ambiguous.Outcome);
            Assert.AreEqual(5, Count("donations"));

            AdminPanelSnapshot snapshot = Engine.GetAdminPanelSnapshot(0);
            Assert.AreEqual(5, snapshot.Donations.Count);
            Assert.AreEqual("journal-ambiguous", snapshot.Donations[0].DonationId);
            Assert.AreEqual("journal-credited", snapshot.Donations[4].DonationId);

            AdminDonationEntry row = snapshot.Donations.Single(d => d.DonationId == "journal-credited");
            Assert.AreEqual("user100", row.DonorName);
            Assert.AreEqual("99.50", row.AmountRub);
            Assert.AreEqual("2025-12-31T23:30:00.0000000Z", row.CreatedUtc);
            Assert.AreEqual("Credited", row.Outcome);
            Assert.AreEqual("3", row.CreditedPaid);
            Assert.IsFalse(row.IsTest);
            Assert.AreEqual("2026-01-01T20:00:00.0000000Z",
                Scalar("SELECT processed_utc FROM donations WHERE donation_id = 'journal-credited';"));
            Assert.AreEqual("donation", Scalar("SELECT donation_type FROM donations WHERE donation_id = 'journal-credited';"));
            Assert.AreEqual(0, Convert.ToInt32(Scalar("SELECT is_test FROM donations WHERE donation_id = 'journal-credited';")));
            Assert.AreEqual(DBNull.Value, Scalar("SELECT test_marked_utc FROM donations WHERE donation_id = 'journal-credited';"));
            CollectionAssert.AreEqual(new[] { "0", "0", "0", "0" },
                snapshot.Donations.Where(d => d.DonationId != "journal-credited").Select(d => d.CreditedPaid).ToArray());
        }

        [Test]
        public void DuplicateDonationKeepsOriginalJournalAndCreditsOnlyOnce()
        {
            Chat();
            DonationRequest request = new DonationRequest
            {
                DonationAlertsId = "journal-duplicate",
                DonorName = "user100",
                AmountRub = 50,
                Message = "тип",
                CreatedUtc = "2025-01-02T03:04:05Z"
            };
            DonationResult first = Engine.ProcessDonation(request);
            Clock.UtcNow = Clock.UtcNow.AddMinutes(1);
            DonationResult duplicate = Process("journal-duplicate", 150, "nobody", "other", "2026-02-03T04:05:06Z");

            Assert.IsFalse(first.IsDuplicate);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(DonationOutcome.Credited, duplicate.Outcome);
            Assert.AreEqual(3, duplicate.PaidTipsCredited);
            Assert.AreEqual(6, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(1, Count("donations"));
            Assert.AreEqual(2, Count("processed_events"));
            Assert.AreEqual(2, Count("ledger"));
            Assert.AreEqual("50", Scalar("SELECT amount_rub FROM donations WHERE donation_id = 'journal-duplicate';"));
            Assert.AreEqual("user100", Scalar("SELECT donor_name FROM donations WHERE donation_id = 'journal-duplicate';"));
            Assert.AreEqual("2025-01-02T03:04:05.0000000Z",
                Scalar("SELECT created_utc FROM donations WHERE donation_id = 'journal-duplicate';"));
            Assert.AreEqual("2026-01-01T20:00:00.0000000Z",
                Scalar("SELECT processed_utc FROM donations WHERE donation_id = 'journal-duplicate';"));
        }

        [Test]
        public void InvalidOptionalCreatedUtcFallsBackToProcessingTime()
        {
            Process("journal-invalid-created", 49, "nobody", "тип", "not-a-date");

            Assert.AreEqual("2026-01-01T20:00:00.0000000Z",
                Scalar("SELECT created_utc FROM donations WHERE donation_id = 'journal-invalid-created';"));
            Assert.AreEqual("2026-01-01T20:00:00.0000000Z",
                Scalar("SELECT processed_utc FROM donations WHERE donation_id = 'journal-invalid-created';"));
        }

        [Test]
        public void MarkDonationTestIsIdempotentAndChangesOnlyStatsAndTestMetadata()
        {
            Chat();
            Donate("journal-real", 50);
            Donate("journal-test", 100);
            Assert.AreEqual("9", Engine.GetAdminPanelSnapshot(0).DonationPaidTotal);
            Assert.IsFalse(Engine.MarkDonationTest("missing-donation"));

            Clock.UtcNow = Clock.UtcNow.AddMinutes(1);
            Assert.IsTrue(Engine.MarkDonationTest("journal-test"));
            string firstMarkedUtc = Convert.ToString(Scalar(
                "SELECT test_marked_utc FROM donations WHERE donation_id = 'journal-test';"));

            BalanceResult balance = Engine.GetBalances("100");
            Assert.AreEqual(3, balance.FreeBalance);
            Assert.AreEqual(12, balance.PaidBalance);
            Assert.AreEqual(1, Count("users"));
            Assert.AreEqual(3, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
            Assert.AreEqual(3, Count("processed_events"));
            Assert.AreEqual(2, Count("donations"));
            Assert.AreEqual("3", Engine.GetAdminPanelSnapshot(0).DonationPaidTotal);
            Assert.AreEqual("2026-01-01T20:01:00.0000000Z", firstMarkedUtc);

            Clock.UtcNow = Clock.UtcNow.AddMinutes(1);
            Assert.IsTrue(Engine.MarkDonationTest("journal-test"));
            Assert.AreEqual(firstMarkedUtc, Scalar(
                "SELECT test_marked_utc FROM donations WHERE donation_id = 'journal-test';"));
            AdminPanelSnapshot snapshot = Engine.GetAdminPanelSnapshot(0);
            Assert.IsTrue(snapshot.Donations.Single(d => d.DonationId == "journal-test").IsTest);
            Assert.IsFalse(snapshot.Donations.Single(d => d.DonationId == "journal-real").IsTest);
            Assert.AreEqual("3", snapshot.DonationPaidTotal);
            Assert.AreEqual(12, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(3, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void DonationSnapshotIsLimitedToLatestFiftyWithIdTieBreak()
        {
            for (int i = 0; i < 51; i++)
                Process("journal-page-" + i.ToString("00"), 49, "nobody", "тип");

            AdminPanelSnapshot snapshot = Engine.GetAdminPanelSnapshot(0);

            Assert.AreEqual(51, Count("donations"));
            Assert.AreEqual(50, snapshot.Donations.Count);
            Assert.AreEqual("journal-page-50", snapshot.Donations[0].DonationId);
            Assert.AreEqual("journal-page-01", snapshot.Donations[49].DonationId);
            Assert.IsFalse(snapshot.Donations.Any(d => d.DonationId == "journal-page-00"));
        }
    }
}
