using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class FakeClock : IClock
    {
        public FakeClock(DateTimeOffset now) { UtcNow = now; }
        public DateTimeOffset UtcNow { get; set; }
    }

    public abstract class TestBase
    {
        protected FakeClock Clock;
        protected TipBotEngine Engine;
        protected string RunDirectory;
        protected string DatabasePath;
        private int _eventSequence;

        [SetUp]
        public virtual void SetUp()
        {
            RunDirectory = Path.Combine(TestContext.CurrentContext.TestDirectory, "test-data", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(RunDirectory);
            DatabasePath = Path.Combine(RunDirectory, "tipbot.db");
            Clock = new FakeClock(new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero));
            Engine = CreateEngine();
        }

        [TearDown]
        public virtual void TearDown()
        {
            SQLiteConnection.ClearAllPools();
            if (Directory.Exists(RunDirectory)) Directory.Delete(RunDirectory, true);
        }

        protected TipBotEngine CreateEngine(TipBotSettings settings = null, TimeZoneInfo timeZone = null)
        {
            return new TipBotEngine(DatabasePath, settings ?? new TipBotSettings(), Clock, timeZone ?? TimeZoneInfo.Utc);
        }

        protected ChatResult Chat(string id = "100", bool isLive = true, string login = null, string displayName = null)
        {
            _eventSequence++;
            return Engine.ProcessChatMessage(new ChatMessageRequest
            {
                EventId = "message-" + _eventSequence,
                TwitchUserId = id,
                Login = login ?? ("user" + id),
                DisplayName = displayName ?? ("User" + id),
                IsLive = isLive
            });
        }

        protected DonationResult Donate(string id, decimal amount, string donor = "user100",
            string message = "тип")
        {
            return Engine.ProcessDonation(new DonationRequest
            {
                DonationAlertsId = id,
                AmountRub = amount,
                DonorName = donor,
                Message = message
            });
        }

        protected TipResult Tip(string eventId, string userId = "100")
        {
            return Engine.ConsumeTip(new TipRequest { EventId = eventId, TwitchUserId = userId });
        }

        protected object Scalar(string sql, params SQLiteParameter[] parameters)
        {
            var builder = new SQLiteConnectionStringBuilder { DataSource = DatabasePath, Version = 3, Pooling = false };
            using (var connection = new SQLiteConnection(builder.ToString()))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                if (parameters != null) command.Parameters.AddRange(parameters);
                return command.ExecuteScalar();
            }
        }

        protected long Count(string table)
        {
            return Convert.ToInt64(Scalar("SELECT COUNT(*) FROM " + table + ";"));
        }
    }
}
