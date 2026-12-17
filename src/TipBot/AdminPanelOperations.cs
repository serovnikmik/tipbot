using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Runtime.Serialization;
using TipBot.Internal;

namespace TipBot
{
    public sealed class AdminPanelSnapshot
    {
        public AdminPanelSnapshot()
        {
            Users = new List<AdminUserEntry>();
            RecentTips = new List<AdminRecentTip>();
            Donations = new List<AdminDonationEntry>();
        }

        public bool Paused { get; set; }
        public List<AdminUserEntry> Users { get; private set; }
        public List<AdminRecentTip> RecentTips { get; private set; }
        public List<AdminDonationEntry> Donations { get; private set; }
        public string DonationPaidTotal { get; set; }
        public string DonationRevenueRub { get; set; }
        public int PaidTipsPerUnit { get; set; }
        public int DonationUnitRub { get; set; }
        public int DailyCap { get; set; }
        public int InitialFree { get; set; }
        public int InitialPaid { get; set; }
        public string Version { get; set; }
        public int DailyGrant { get; set; }
    }

    public sealed class AdminUserEntry
    {
        public string TwitchUserId { get; set; }
        public string Login { get; set; }
        public string DisplayName { get; set; }
        public long FreeBalance { get; set; }
        public long PaidBalance { get; set; }
        public string Note { get; set; }
        public bool TipBlocked { get; set; }
    }

    public sealed class AdminRecentTip
    {
        public string DisplayName { get; set; }
        public string CreatedUtc { get; set; }
        public string OutboxStatus { get; set; }
    }

    public sealed class AdminDonationEntry
    {
        public string DonationId { get; set; }
        public string DonorName { get; set; }
        public string AmountRub { get; set; }
        public string CreatedUtc { get; set; }
        public string Outcome { get; set; }
        public string CreditedPaid { get; set; }
        public bool IsTest { get; set; }
    }

    public sealed class AdminPaidAdjustmentRequest
    {
        public string RequestId { get; set; }
        public string TwitchUserId { get; set; }
        public int Delta { get; set; }
        public long? Value { get; set; }
    }

    public sealed class AdminDailyAdjustmentRequest
    {
        public string RequestId { get; set; }
        public string TwitchUserId { get; set; }
        public int Delta { get; set; }
        public long? Value { get; set; }
    }

    public sealed class AdminUserNoteRequest
    {
        public string RequestId { get; set; }
        public string TwitchUserId { get; set; }
        public string Note { get; set; }
    }

    [DataContract]
    public sealed class AdminUserNoteResult
    {
        [DataMember(Order = 1)] public AdminUserNoteOutcome Outcome { get; set; }
        [DataMember(Order = 2)] public bool IsDuplicate { get; set; }
        [DataMember(Order = 3)] public string TwitchUserId { get; set; }
        [DataMember(Order = 4)] public string Login { get; set; }
        [DataMember(Order = 5)] public string TargetDisplayName { get; set; }
        [DataMember(Order = 6)] public long FreeBalance { get; set; }
        [DataMember(Order = 7)] public long PaidBalance { get; set; }
        [DataMember(Order = 8)] public string Note { get; set; }
        [DataMember(Order = 9)] public bool TipBlocked { get; set; }
    }

    public enum AdminUserNoteOutcome
    {
        Success,
        UnknownUser
    }

    [DataContract]
    public sealed class AdminPaidAdjustmentResult
    {
        [DataMember(Order = 1)] public AdminPaidAdjustmentOutcome Outcome { get; set; }
        [DataMember(Order = 2)] public bool IsDuplicate { get; set; }
        [DataMember(Order = 3)] public string TwitchUserId { get; set; }
        [DataMember(Order = 4)] public string TargetDisplayName { get; set; }
        [DataMember(Order = 5)] public long FreeBalance { get; set; }
        [DataMember(Order = 6)] public long PaidBalance { get; set; }
    }

    public enum AdminPaidAdjustmentOutcome
    {
        Success,
        UnknownUser,
        NoBalance
    }

    [DataContract]
    public sealed class AdminDailyAdjustmentResult
    {
        [DataMember(Order = 1)] public AdminDailyAdjustmentOutcome Outcome { get; set; }
        [DataMember(Order = 2)] public bool IsDuplicate { get; set; }
        [DataMember(Order = 3)] public string TwitchUserId { get; set; }
        [DataMember(Order = 4)] public string Login { get; set; }
        [DataMember(Order = 5)] public string TargetDisplayName { get; set; }
        [DataMember(Order = 6)] public long FreeBalance { get; set; }
        [DataMember(Order = 7)] public long PaidBalance { get; set; }
        [DataMember(Order = 8)] public string Note { get; set; }
        [DataMember(Order = 9)] public bool TipBlocked { get; set; }
    }

    public enum AdminDailyAdjustmentOutcome
    {
        Success,
        UnknownUser,
        NoBalance,
        CapReached
    }

    public sealed partial class TipBotEngine
    {
        public AdminPanelSnapshot GetAdminPanelSnapshot(int recentLimit)
        {
            if (recentLimit == 0) recentLimit = 50;
            if (recentLimit < 1 || recentLimit > 100)
                throw new ArgumentOutOfRangeException("recentLimit", "Recent tip limit must be between 1 and 100, or 0 for the default.");

            return _database.Read(connection =>
            {
                AdminSettingsInfo settings = GetAdminSettings(connection);
                var snapshot = new AdminPanelSnapshot
                {
                    Paused = GetTipsPaused(connection),
                    Version = TipBotVersion.Current,
                    PaidTipsPerUnit = settings.PaidTipsPerUnit,
                    DonationUnitRub = settings.DonationUnitRub,
                    DailyCap = settings.DailyCap,
                    InitialFree = settings.InitialFree,
                    InitialPaid = settings.InitialPaid,
                    DailyGrant = settings.DailyGrant,
                    DonationRevenueRub = ReadDonationRevenue(connection),
                    DonationPaidTotal = Convert.ToInt64(SqliteDatabase.Scalar(connection, @"
SELECT COALESCE(SUM(paid_delta), 0) FROM ledger
WHERE event_type = 'donation' AND paid_delta > 0
  AND NOT EXISTS (
      SELECT 1 FROM donations
      WHERE donations.donation_id = ledger.event_key AND donations.is_test = 1
  );"), CultureInfo.InvariantCulture)
                        .ToString(CultureInfo.InvariantCulture)
                };

                foreach (UserRecord user in UserStore.FindAll(connection))
                {
                    snapshot.Users.Add(new AdminUserEntry
                    {
                        TwitchUserId = user.TwitchUserId,
                        Login = user.Login,
                        DisplayName = user.DisplayName,
                        FreeBalance = user.FreeBalance,
                        PaidBalance = user.PaidBalance,
                        Note = user.Note,
                        TipBlocked = user.TipBlocked
                    });
                }

                using (SQLiteCommand command = SqliteDatabase.Command(connection, @"
SELECT users.display_name, ledger.created_utc, COALESCE(outbox.status, '') FROM ledger
INNER JOIN users ON users.twitch_user_id = ledger.twitch_user_id
LEFT JOIN outbox ON outbox.source_event_type = 'tip' AND outbox.source_event_key = ledger.event_key
WHERE ledger.event_type = 'tip'
ORDER BY ledger.ledger_id DESC LIMIT $limit;"))
                {
                    command.Parameters.AddWithValue("$limit", recentLimit);
                    using (SQLiteDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            snapshot.RecentTips.Add(new AdminRecentTip
                            {
                                DisplayName = reader.GetString(0),
                                CreatedUtc = reader.GetString(1),
                                OutboxStatus = reader.GetString(2)
                            });
                        }
                    }
                }

                using (SQLiteCommand command = SqliteDatabase.Command(connection, @"
SELECT donation_id, donor_name, amount_rub, created_utc, outcome, credited_paid, is_test
FROM donations ORDER BY processed_utc DESC, donation_id DESC LIMIT 50;"))
                using (SQLiteDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        snapshot.Donations.Add(new AdminDonationEntry
                        {
                            DonationId = reader.GetString(0),
                            DonorName = reader.GetString(1),
                            AmountRub = reader.GetString(2),
                            CreatedUtc = reader.GetString(3),
                            Outcome = reader.GetString(4),
                            CreditedPaid = reader.GetInt64(5).ToString(CultureInfo.InvariantCulture),
                            IsTest = reader.GetInt64(6) == 1
                        });
                    }
                }

                return snapshot;
            });
        }

        public bool GetTipsPaused()
        {
            return _database.Read(connection => GetTipsPaused(connection));
        }

        public void SetTipsPaused(bool paused)
        {
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);
            _database.Write(connection =>
            {
                SqliteDatabase.Execute(connection, @"
INSERT INTO app_state(key, value, updated_utc) VALUES ('tips_paused', $value, $now)
ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_utc = excluded.updated_utc;",
                    SqliteDatabase.Parameter("$value", paused ? "1" : "0"),
                    SqliteDatabase.Parameter("$now", nowUtc));
                return true;
            });
        }

        public bool MarkDonationTest(string donationId)
        {
            string id = Guard.Required(donationId, "donationId");
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);
            return _database.Write(connection =>
            {
                int updated = SqliteDatabase.Execute(connection, @"
UPDATE donations SET is_test = 1, test_marked_utc = COALESCE(test_marked_utc, $now)
WHERE donation_id = $id;",
                    SqliteDatabase.Parameter("$now", nowUtc), SqliteDatabase.Parameter("$id", id));
                return updated == 1;
            });
        }

        public const int MaxAdminUserNoteLength = 1000;

        public AdminUserNoteResult SetAdminUserNote(AdminUserNoteRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            string requestId = Guard.Required(request.RequestId, "RequestId");
            string userId = Guard.TwitchId(request.TwitchUserId);
            foreach (char c in userId)
                if (c < '0' || c > '9') throw new ArgumentException("TwitchUserId must be numeric.", "TwitchUserId");
            if (request.Note == null) throw new ArgumentNullException("Note");
            if (request.Note.Length > MaxAdminUserNoteLength)
                throw new ArgumentOutOfRangeException("Note", "Admin user note must contain at most 1000 characters.");
            if (request.Note.IndexOf('\0') >= 0)
                throw new ArgumentException("Admin user note must not contain NUL characters.", "Note");
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);

            return _database.Write(connection =>
            {
                AdminUserNoteResult duplicate;
                if (EventStore.TryGet(connection, SqliteDatabase.AdminPanelNoteEvent, requestId, out duplicate))
                {
                    duplicate.IsDuplicate = true;
                    return duplicate;
                }

                UserRecord user = UserStore.FindById(connection, userId);
                AdminUserNoteResult result;
                if (user == null)
                {
                    result = new AdminUserNoteResult
                    {
                        Outcome = AdminUserNoteOutcome.UnknownUser,
                        TwitchUserId = userId,
                        Note = request.Note
                    };
                }
                else
                {
                    UserStore.UpdateNote(connection, userId, request.Note, nowUtc);
                    user.Note = request.Note;
                    result = new AdminUserNoteResult
                    {
                        Outcome = AdminUserNoteOutcome.Success,
                        TwitchUserId = user.TwitchUserId,
                        Login = user.Login,
                        TargetDisplayName = user.DisplayName,
                        FreeBalance = user.FreeBalance,
                        PaidBalance = user.PaidBalance,
                        Note = user.Note,
                        TipBlocked = user.TipBlocked
                    };
                }

                EventStore.Save(connection, SqliteDatabase.AdminPanelNoteEvent, requestId, result, nowUtc);
                return result;
            });
        }

        public AdminPaidAdjustmentResult AdjustPaidBalance(AdminPaidAdjustmentRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            string requestId = Guard.Required(request.RequestId, "RequestId");
            string userId = Guard.TwitchId(request.TwitchUserId);
            if (request.Value.HasValue)
            {
                if (request.Delta != 0) throw new ArgumentException("Specify either Delta or Value, not both.");
                if (request.Value.Value < 0) throw new ArgumentOutOfRangeException("Value", "Paid balance cannot be negative.");
            }
            else if (request.Delta != 1 && request.Delta != -1)
                throw new ArgumentOutOfRangeException("Delta", "Paid balance adjustment must be either +1 or -1.");
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);

            return _database.Write(connection =>
            {
                AdminPaidAdjustmentResult duplicate;
                if (EventStore.TryGet(connection, SqliteDatabase.AdminPanelAdjustEvent, requestId, out duplicate))
                {
                    duplicate.IsDuplicate = true;
                    return duplicate;
                }

                UserRecord user = UserStore.FindById(connection, userId);
                AdminPaidAdjustmentResult result;
                if (user == null)
                {
                    result = new AdminPaidAdjustmentResult
                    {
                        Outcome = AdminPaidAdjustmentOutcome.UnknownUser,
                        TwitchUserId = userId
                    };
                }
                else if (!request.Value.HasValue && request.Delta < 0 && user.PaidBalance == 0)
                {
                    result = AdjustmentResult(AdminPaidAdjustmentOutcome.NoBalance, user);
                }
                else
                {
                    long delta = request.Value.HasValue ? request.Value.Value - user.PaidBalance : request.Delta;
                    if (!request.Value.HasValue && delta > 0 && user.PaidBalance == long.MaxValue)
                        throw new OverflowException("Paid balance overflow.");
                    if (delta != 0)
                    {
                        user.PaidBalance += delta;
                        UserStore.UpdateBalances(connection, userId, user.FreeBalance, user.PaidBalance, nowUtc);
                        EventStore.AddLedger(connection, userId, SqliteDatabase.AdminPanelAdjustEvent, requestId,
                            0, delta, SqliteDatabase.AdminPanelAdjustEvent, nowUtc);
                    }
                    result = AdjustmentResult(AdminPaidAdjustmentOutcome.Success, user);
                }

                EventStore.Save(connection, SqliteDatabase.AdminPanelAdjustEvent, requestId, result, nowUtc);
                return result;
            });
        }

        private static AdminPaidAdjustmentResult AdjustmentResult(AdminPaidAdjustmentOutcome outcome, UserRecord user)
        {
            return new AdminPaidAdjustmentResult
            {
                Outcome = outcome,
                TwitchUserId = user.TwitchUserId,
                TargetDisplayName = user.DisplayName,
                FreeBalance = user.FreeBalance,
                PaidBalance = user.PaidBalance
            };
        }

        public AdminDailyAdjustmentResult AdjustDailyBalance(AdminDailyAdjustmentRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            string requestId = Guard.Required(request.RequestId, "RequestId");
            Guid parsedRequestId;
            if (!string.Equals(request.RequestId, requestId, StringComparison.Ordinal)
                || !Guid.TryParseExact(requestId, "D", out parsedRequestId))
                throw new ArgumentException("RequestId must be a canonical UUID.", "RequestId");
            requestId = parsedRequestId.ToString("D");
            string userId = Guard.TwitchId(request.TwitchUserId);
            if (!string.Equals(request.TwitchUserId, userId, StringComparison.Ordinal))
                throw new ArgumentException("TwitchUserId must be numeric.", "TwitchUserId");
            foreach (char c in userId)
                if (c < '0' || c > '9') throw new ArgumentException("TwitchUserId must be numeric.", "TwitchUserId");
            if (request.Value.HasValue)
            {
                if (request.Delta != 0) throw new ArgumentException("Specify either Delta or Value, not both.");
                if (request.Value.Value < 0) throw new ArgumentOutOfRangeException("Value", "Daily balance cannot be negative.");
            }
            else if (request.Delta != 1 && request.Delta != -1)
                throw new ArgumentOutOfRangeException("Delta", "Daily balance adjustment must be either +1 or -1.");
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);

            return _database.Write(connection =>
            {
                AdminDailyAdjustmentResult duplicate;
                if (EventStore.TryGet(connection, SqliteDatabase.AdminPanelDailyEvent, requestId, out duplicate))
                {
                    duplicate.IsDuplicate = true;
                    return duplicate;
                }

                UserRecord user = UserStore.FindById(connection, userId);
                AdminDailyAdjustmentResult result;
                if (user == null)
                {
                    result = new AdminDailyAdjustmentResult
                    {
                        Outcome = AdminDailyAdjustmentOutcome.UnknownUser,
                        TwitchUserId = userId
                    };
                }
                else if (!request.Value.HasValue && request.Delta < 0 && user.FreeBalance == 0)
                {
                    result = DailyAdjustmentResult(AdminDailyAdjustmentOutcome.NoBalance, user);
                }
                else if ((request.Value.HasValue && request.Value.Value > GetAdminSettings(connection).DailyCap)
                    || (!request.Value.HasValue && request.Delta > 0 && user.FreeBalance >= GetAdminSettings(connection).DailyCap))
                {
                    result = DailyAdjustmentResult(AdminDailyAdjustmentOutcome.CapReached, user);
                }
                else
                {
                    long delta = request.Value.HasValue ? request.Value.Value - user.FreeBalance : request.Delta;
                    if (delta != 0)
                    {
                        user.FreeBalance += delta;
                        UserStore.UpdateBalances(connection, userId, user.FreeBalance, user.PaidBalance, nowUtc);
                        EventStore.AddLedger(connection, userId, SqliteDatabase.AdminPanelDailyEvent, requestId,
                            delta, 0, SqliteDatabase.AdminPanelDailyEvent, nowUtc);
                    }
                    result = DailyAdjustmentResult(AdminDailyAdjustmentOutcome.Success, user);
                }

                EventStore.Save(connection, SqliteDatabase.AdminPanelDailyEvent, requestId, result, nowUtc);
                return result;
            });
        }

        private static AdminDailyAdjustmentResult DailyAdjustmentResult(AdminDailyAdjustmentOutcome outcome, UserRecord user)
        {
            return new AdminDailyAdjustmentResult
            {
                Outcome = outcome,
                TwitchUserId = user.TwitchUserId,
                Login = user.Login,
                TargetDisplayName = user.DisplayName,
                FreeBalance = user.FreeBalance,
                PaidBalance = user.PaidBalance,
                Note = user.Note,
                TipBlocked = user.TipBlocked
            };
        }

        private static string ReadDonationRevenue(SQLiteConnection connection)
        {
            decimal revenue = 0;
            using (SQLiteCommand command = SqliteDatabase.Command(connection, @"
SELECT amount_rub FROM donations WHERE outcome = 'Credited' AND is_test = 0;"))
            using (SQLiteDataReader reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    decimal amount;
                    if (!decimal.TryParse(reader.GetString(0), NumberStyles.Number, CultureInfo.InvariantCulture, out amount))
                        throw new InvalidOperationException("Stored donation amount is not a valid invariant decimal.");
                    revenue += amount;
                }
            }
            return revenue.ToString("0.00", CultureInfo.InvariantCulture);
        }

        private static bool GetTipsPaused(SQLiteConnection connection)
        {
            object value = SqliteDatabase.Scalar(connection,
                "SELECT value FROM app_state WHERE key = 'tips_paused';");
            return value != null && string.Equals(Convert.ToString(value, CultureInfo.InvariantCulture), "1", StringComparison.Ordinal);
        }
    }
}
