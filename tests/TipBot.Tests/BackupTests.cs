using System;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class BackupTests : TestBase
    {
        [Test]
        public void OnlineBackupCanBeOpenedAsAConsistentRestore()
        {
            Chat();
            Donate("backup-donation", 149);
            Tip("backup-tip");
            string backupDirectory = Path.Combine(RunDirectory, "backups");

            BackupResult backup = Engine.Backup(backupDirectory);

            Assert.IsTrue(backup.IntegrityCheckPassed);
            Assert.IsTrue(File.Exists(backup.BackupPath));
            AssertIntegrity(backup.BackupPath);
            var restored = new TipBotEngine(backup.BackupPath, new TipBotSettings(), Clock, TimeZoneInfo.Utc);
            BalanceResult balance = restored.GetBalances("100");
            Assert.AreEqual(2, balance.FreeBalance);
            Assert.AreEqual(9, balance.PaidBalance);
            OutboxItem queued = restored.GetPendingOutbox().Single();
            Assert.AreEqual("User100 типнул RAKIYANA", queued.Payload);
            Assert.AreEqual(3, Convert.ToInt64(ScalarOn(backup.BackupPath, "SELECT COUNT(*) FROM ledger;")));
        }

        [Test]
        public void RetentionKeepsOnlyNewestValidBackups()
        {
            Chat();
            string backupDirectory = Path.Combine(RunDirectory, "backups");
            Engine.Backup(backupDirectory, 2);
            Clock.UtcNow = Clock.UtcNow.AddSeconds(1);
            Engine.Backup(backupDirectory, 2);
            Clock.UtcNow = Clock.UtcNow.AddSeconds(1);
            BackupResult third = Engine.Backup(backupDirectory, 2);

            string[] files = Directory.GetFiles(backupDirectory, "tipbot-*.db");
            Assert.AreEqual(1, third.DeletedBackups);
            Assert.AreEqual(2, files.Length);
            Assert.IsTrue(files.Contains(third.BackupPath));
            foreach (string file in files) AssertIntegrity(file);
        }

        [Test]
        public void BackupWorksWhileIndependentDonationsAreBeingWritten()
        {
            Chat();
            TipBotEngine[] engines = Enumerable.Range(0, 4).Select(_ => CreateEngine()).ToArray();
            Task writers = Task.Run(() => Parallel.For(0, 16, i =>
            {
                engines[i % engines.Length].ProcessDonation(new DonationRequest
                {
                    DonationAlertsId = "online-backup-" + i,
                    DonorName = "user100",
                    AmountRub = 50,
                    Message = "тип"
                });
            }));

            BackupResult backup = Engine.Backup(Path.Combine(RunDirectory, "backups"));
            writers.Wait();

            AssertIntegrity(backup.BackupPath);
            Assert.AreEqual(51, Engine.GetBalances("100").PaidBalance);
            long restoredPaid = Convert.ToInt64(ScalarOn(backup.BackupPath,
                "SELECT paid_balance FROM users WHERE twitch_user_id = '100';"));
            Assert.GreaterOrEqual(restoredPaid, 0);
            Assert.LessOrEqual(restoredPaid, 51);
            Assert.AreEqual(0, restoredPaid % 3);
        }

        private static void AssertIntegrity(string path)
        {
            Assert.AreEqual("ok", ScalarOn(path, "PRAGMA integrity_check;"));
            Assert.IsNull(ScalarOn(path, "PRAGMA foreign_key_check;"));
        }

        private static object ScalarOn(string path, string sql)
        {
            var builder = new SQLiteConnectionStringBuilder { DataSource = path, Version = 3, Pooling = false };
            using (var connection = new SQLiteConnection(builder.ToString()))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                return command.ExecuteScalar();
            }
        }
    }
}
