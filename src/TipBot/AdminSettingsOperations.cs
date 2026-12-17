using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Runtime.Serialization;
using TipBot.Internal;

namespace TipBot
{
    public sealed class AdminSettingsRequest
    {
        public string RequestId { get; set; }
        public int PaidTipsPerUnit { get; set; }
        public int DonationUnitRub { get; set; }
        public int DailyCap { get; set; }
        public int InitialFree { get; set; }
        public int InitialPaid { get; set; }
        public int? DailyGrant { get; set; }
    }

    public sealed class AdminSettingsInfo
    {
        public int PaidTipsPerUnit { get; set; }
        public int DonationUnitRub { get; set; }
        public int DailyCap { get; set; }
        public int InitialFree { get; set; }
        public int InitialPaid { get; set; }
        public int DailyGrant { get; set; }
    }

    [DataContract]
    public sealed class AdminSettingsResult
    {
        public AdminSettingsResult()
        {
            Users = new List<AdminUserEntry>();
        }

        [DataMember(Order = 1)] public bool Ok { get; set; }
        [DataMember(Order = 2)] public bool IsDuplicate { get; set; }
        [DataMember(Order = 3)] public int PaidTipsPerUnit { get; set; }
        [DataMember(Order = 4)] public int DonationUnitRub { get; set; }
        [DataMember(Order = 5)] public int DailyCap { get; set; }
        [DataMember(Order = 6)] public int InitialFree { get; set; }
        [DataMember(Order = 7)] public int InitialPaid { get; set; }
        [DataMember(Order = 8)] public List<AdminUserEntry> Users { get; private set; }
        [DataMember(Order = 9)] public int DailyGrant { get; set; }
    }

    public sealed partial class TipBotEngine
    {
        private const string DailyCapKey = "daily_cap";
        private const string InitialFreeKey = "initial_free";
        private const string InitialPaidKey = "initial_paid";
        private const string DailyGrantKey = "daily_grant";

        public AdminSettingsResult SetAdminSettings(AdminSettingsRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            string requestId = Guard.Required(request.RequestId, "RequestId");
            ValidateAdminSettings(request);
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);

            return _database.Write(connection =>
            {
                AdminSettingsInfo current = GetAdminSettings(connection);
                int dailyGrant = request.DailyGrant ?? current.DailyGrant;
                AdminSettingsResult stored;
                if (EventStore.TryGet(connection, SqliteDatabase.AdminPanelSettingsEvent, requestId, out stored))
                    return AdminSettingsResult(connection, current, true);

                List<UserRecord> conversions = new List<UserRecord>();
                if (request.DailyCap < current.DailyCap)
                {
                    conversions = UserStore.FindWithFreeBalanceAbove(connection, request.DailyCap);
                    foreach (UserRecord user in conversions)
                    {
                        long excess = user.FreeBalance - request.DailyCap;
                        if (user.PaidBalance > long.MaxValue - excess)
                            throw new OverflowException("Paid balance overflow during daily cap conversion.");
                    }
                }

                SetAppStateValue(connection, PaidTipsPerUnitKey, request.PaidTipsPerUnit, nowUtc);
                SetAppStateValue(connection, DonationUnitRubKey, request.DonationUnitRub, nowUtc);
                SetAppStateValue(connection, DailyCapKey, request.DailyCap, nowUtc);
                SetAppStateValue(connection, InitialFreeKey, request.InitialFree, nowUtc);
                SetAppStateValue(connection, InitialPaidKey, request.InitialPaid, nowUtc);
                SetAppStateValue(connection, DailyGrantKey, dailyGrant, nowUtc);

                foreach (UserRecord user in conversions)
                {
                    long excess = user.FreeBalance - request.DailyCap;
                    user.FreeBalance = request.DailyCap;
                    user.PaidBalance += excess;
                    UserStore.UpdateBalances(connection, user.TwitchUserId, user.FreeBalance, user.PaidBalance, nowUtc);
                    EventStore.AddLedger(connection, user.TwitchUserId, SqliteDatabase.AdminPanelSettingsEvent,
                        requestId + ":" + user.TwitchUserId, -excess, excess, "daily-cap-decrease", nowUtc);
                }

                var saved = new AdminSettingsInfo
                {
                    PaidTipsPerUnit = request.PaidTipsPerUnit,
                    DonationUnitRub = request.DonationUnitRub,
                    DailyCap = request.DailyCap,
                    InitialFree = request.InitialFree,
                    InitialPaid = request.InitialPaid,
                    DailyGrant = dailyGrant
                };
                AdminSettingsResult result = AdminSettingsResult(connection, saved, false);
                EventStore.Save(connection, SqliteDatabase.AdminPanelSettingsEvent, requestId, result, nowUtc);
                return result;
            });
        }

        private static void ValidateAdminSettings(AdminSettingsRequest request)
        {
            if (request.PaidTipsPerUnit <= 0)
                throw new ArgumentOutOfRangeException("PaidTipsPerUnit", "Paid tips per unit must be positive.");
            if (request.DonationUnitRub <= 0)
                throw new ArgumentOutOfRangeException("DonationUnitRub", "Donation unit must be positive.");
            if (request.DailyCap <= 0)
                throw new ArgumentOutOfRangeException("DailyCap", "Daily cap must be positive.");
            if (request.InitialFree < 0)
                throw new ArgumentOutOfRangeException("InitialFree", "Initial free balance cannot be negative.");
            if (request.InitialPaid < 0)
                throw new ArgumentOutOfRangeException("InitialPaid", "Initial paid balance cannot be negative.");
            if (request.DailyGrant < 0)
                throw new ArgumentOutOfRangeException("DailyGrant", "Daily grant cannot be negative.");
            if (request.InitialFree > request.DailyCap)
                throw new ArgumentException("Initial free balance cannot exceed the daily cap.", "InitialFree");
        }

        private AdminSettingsInfo GetAdminSettings(SQLiteConnection connection)
        {
            int dailyCap = StrictAppStateValue(connection, DailyCapKey, _settings.FreeBalanceCap, 1);
            var result = new AdminSettingsInfo
            {
                PaidTipsPerUnit = DonationPricingValue(connection, PaidTipsPerUnitKey, _settings.PaidTipsPerUnit),
                DonationUnitRub = DonationPricingValue(connection, DonationUnitRubKey, _settings.DonationUnitRub),
                DailyCap = dailyCap,
                InitialFree = StrictAppStateValue(connection, InitialFreeKey, Math.Min(3, dailyCap), 0),
                InitialPaid = StrictAppStateValue(connection, InitialPaidKey, 3, 0),
                DailyGrant = StrictAppStateValue(connection, DailyGrantKey, 1, 0)
            };
            if (result.InitialFree > result.DailyCap)
                throw new InvalidOperationException("Stored initial free balance exceeds the daily cap.");
            return result;
        }

        private static int StrictAppStateValue(SQLiteConnection connection, string key, int fallback, int minimum)
        {
            object stored = SqliteDatabase.Scalar(connection,
                "SELECT value FROM app_state WHERE key = $key;", SqliteDatabase.Parameter("$key", key));
            if (stored == null) return fallback;
            int value;
            if (!int.TryParse(Convert.ToString(stored, CultureInfo.InvariantCulture), NumberStyles.None,
                    CultureInfo.InvariantCulture, out value) || value < minimum)
                throw new InvalidOperationException("Stored setting '" + key + "' is invalid.");
            return value;
        }

        private static AdminSettingsResult AdminSettingsResult(SQLiteConnection connection,
            AdminSettingsInfo settings, bool duplicate)
        {
            var result = new AdminSettingsResult
            {
                Ok = true,
                IsDuplicate = duplicate,
                PaidTipsPerUnit = settings.PaidTipsPerUnit,
                DonationUnitRub = settings.DonationUnitRub,
                DailyCap = settings.DailyCap,
                InitialFree = settings.InitialFree,
                InitialPaid = settings.InitialPaid,
                DailyGrant = settings.DailyGrant
            };
            foreach (UserRecord user in UserStore.FindAll(connection))
            {
                result.Users.Add(new AdminUserEntry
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
            return result;
        }
    }
}
