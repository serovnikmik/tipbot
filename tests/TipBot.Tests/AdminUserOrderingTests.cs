using System;
using System.Data.SQLite;
using System.Linq;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class AdminUserOrderingTests : TestBase
    {
        private void Execute(string sql)
        {
            var builder = new SQLiteConnectionStringBuilder { DataSource = DatabasePath, Version = 3, Pooling = false };
            using (var connection = new SQLiteConnection(builder.ToString()))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                command.ExecuteNonQuery();
            }
        }

        private static string[] UserIds(AdminPanelSnapshot snapshot)
        {
            return snapshot.Users.Select(user => user.TwitchUserId).ToArray();
        }

        private static string[] UserIds(AdminSettingsResult result)
        {
            return result.Users.Select(user => user.TwitchUserId).ToArray();
        }

        [Test]
        public void SnapshotOrdersByLatestSuccessfulTipThenAlphabeticalNeverTipped()
        {
            Chat("100", displayName: "Zulu");
            Chat("200", displayName: "Alpha");
            Chat("300", displayName: "Middle");
            Chat("400", displayName: "Beta");

            Assert.AreEqual(TipOutcome.Success, Tip("order-tip-100", "100").Outcome);
            Assert.AreEqual(TipOutcome.Success, Tip("order-tip-300", "300").Outcome);
            Execute(@"UPDATE ledger SET created_utc = '2099-01-01T00:00:00.0000000Z' WHERE event_key = 'order-tip-100';
UPDATE ledger SET created_utc = '2020-01-01T00:00:00.0000000Z' WHERE event_key = 'order-tip-300';");

            CollectionAssert.AreEqual(new[] { "300", "100", "200", "400" }, UserIds(Engine.GetAdminPanelSnapshot(0)));

            Assert.AreEqual(TipOutcome.Success, Tip("order-tip-100-new", "100").Outcome);
            CollectionAssert.AreEqual(new[] { "100", "300", "200", "400" }, UserIds(Engine.GetAdminPanelSnapshot(0)));
        }

        [Test]
        public void OnlySuccessfulTipLedgerRowsChangeUserOrder()
        {
            Chat("100");
            Chat("200");
            Tip("order-initial-tip", "100");
            Donate("order-donation", 50, donor: "user200");
            Engine.AdjustDailyBalance(new AdminDailyAdjustmentRequest { RequestId = Guid.NewGuid().ToString("D"), TwitchUserId = "200", Delta = -1 });
            CollectionAssert.AreEqual(new[] { "100", "200" }, UserIds(Engine.GetAdminPanelSnapshot(0)));

            Engine.SetTipsPaused(true);
            Assert.AreEqual(TipOutcome.Paused, Tip("order-paused", "200").Outcome);
            Engine.SetTipsPaused(false);
            Engine.SetUserTipBlocked(new UserTipBlockRequest { RequestId = "order-block", TwitchUserId = "200", Blocked = true });
            Assert.AreEqual(TipOutcome.Blocked, Tip("order-blocked", "200").Outcome);
            Engine.SetUserTipBlocked(new UserTipBlockRequest { RequestId = "order-unblock", TwitchUserId = "200", Blocked = false });
            Execute("UPDATE users SET free_balance = 0, paid_balance = 0 WHERE twitch_user_id = '200';");
            Assert.AreEqual(TipOutcome.NoBalance, Tip("order-empty", "200").Outcome);
            Assert.IsTrue(Tip("order-initial-tip", "100").IsDuplicate);
            CollectionAssert.AreEqual(new[] { "100", "200" }, UserIds(Engine.GetAdminPanelSnapshot(0)));

            Execute("UPDATE users SET paid_balance = 1 WHERE twitch_user_id = '200';");
            Assert.AreEqual(TipOutcome.Success, Tip("order-success-200", "200").Outcome);
            CollectionAssert.AreEqual(new[] { "200", "100" }, UserIds(Engine.GetAdminPanelSnapshot(0)));
        }

        [Test]
        public void SnapshotAndFreshOrDuplicateSettingsResponsesShareCanonicalOrder()
        {
            Chat("100");
            Chat("200");
            Chat("300");
            Tip("settings-order-100", "100");
            Tip("settings-order-200", "200");
            string requestId = Guid.NewGuid().ToString("D");
            AdminSettingsRequest request = new AdminSettingsRequest
            {
                RequestId = requestId,
                PaidTipsPerUnit = 3,
                DonationUnitRub = 50,
                DailyCap = 3,
                InitialFree = 3,
                InitialPaid = 3,
                DailyGrant = 1
            };

            AdminSettingsResult saved = Engine.SetAdminSettings(request);
            string[] expected = { "200", "100", "300" };
            CollectionAssert.AreEqual(expected, UserIds(saved));
            CollectionAssert.AreEqual(expected, UserIds(Engine.GetAdminPanelSnapshot(0)));

            Tip("settings-order-300", "300");
            AdminSettingsResult duplicate = Engine.SetAdminSettings(new AdminSettingsRequest
            {
                RequestId = requestId,
                PaidTipsPerUnit = 9,
                DonationUnitRub = 90,
                DailyCap = 9,
                InitialFree = 9,
                InitialPaid = 9,
                DailyGrant = 9
            });
            string[] current = { "300", "200", "100" };
            Assert.IsTrue(duplicate.IsDuplicate);
            CollectionAssert.AreEqual(current, UserIds(duplicate));
            CollectionAssert.AreEqual(current, UserIds(Engine.GetAdminPanelSnapshot(0)));
        }
    }
}
