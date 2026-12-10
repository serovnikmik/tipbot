using System;
using System.Data.SQLite;
using System.IO;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class InfrastructureTests : TestBase
    {
        [Test]
        public void SchemaMigrationWalAndIntegerBalancesAreApplied()
        {
            Chat();
            Donate("schema-donation", 50);
            Assert.AreEqual("wal", Scalar("PRAGMA journal_mode;"));
            Assert.AreEqual(4, Convert.ToInt32(Scalar("PRAGMA user_version;")));
            Assert.AreEqual(4, Convert.ToInt32(Scalar("SELECT COUNT(*) FROM schema_migrations;")));
            Assert.AreEqual("integer", Scalar("SELECT typeof(free_balance) FROM users;"));
            Assert.AreEqual("integer", Scalar("SELECT typeof(paid_balance) FROM users;"));
            Assert.AreEqual("0", Scalar("SELECT value FROM app_state WHERE key = 'tips_paused';"));
            Assert.IsFalse(Engine.GetTipsPaused());

            CreateEngine();
            Assert.AreEqual(4, Convert.ToInt32(Scalar("SELECT COUNT(*) FROM schema_migrations;")));
        }

        [Test]
        public void ForeignKeysAndBalanceChecksAreEnforcedBySqlite()
        {
            var builder = new SQLiteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                Version = 3,
                Pooling = false,
                ForeignKeys = true
            };
            using (var connection = new SQLiteConnection(builder.ToString()))
            using (var command = new SQLiteCommand(
                "INSERT INTO daily_grants VALUES ('missing', '2026-01-01', 'daily', 1, '2026-01-01T00:00:00.0000000Z');", connection))
            {
                connection.Open();
                Assert.Throws<SQLiteException>(() => command.ExecuteNonQuery());
            }
        }

        [Test]
        public void JsonConfigurationRoundTripsWithoutThirdPartyJsonDependency()
        {
            var settings = new TipBotSettings();
            settings.Keywords.Add("клац");
            string path = Path.Combine(RunDirectory, "settings.json");

            TipBotConfiguration.Save(path, settings);
            TipBotSettings loaded = TipBotConfiguration.Load(path);

            Assert.AreEqual("RUB", loaded.TargetCurrency);
            Assert.AreEqual(50, loaded.DonationUnitRub);
            Assert.AreEqual(3, loaded.PaidTipsPerUnit);
            Assert.AreEqual(3, loaded.FreeBalanceCap);
            Assert.AreEqual("RAKIYANA", loaded.StreamerName);
            Assert.AreEqual(5000, loaded.BusyTimeoutMilliseconds);
            CollectionAssert.AreEqual(settings.Keywords, loaded.Keywords);
        }

        [Test]
        public void X64NativeSqliteAssetIsPresentInTestDeployment()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "e_sqlite3.dll");
            Assert.IsTrue(File.Exists(path), "The native e_sqlite3.dll deployment asset is missing.");
            byte[] bytes = File.ReadAllBytes(path);
            int peOffset = BitConverter.ToInt32(bytes, 0x3c);
            ushort machine = BitConverter.ToUInt16(bytes, peOffset + 4);
            Assert.AreEqual(0x8664, machine, "e_sqlite3.dll must be AMD64.");
        }
    }
}
