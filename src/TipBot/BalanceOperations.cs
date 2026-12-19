using System;
using System.Collections.Generic;
using System.Data.SQLite;
using TipBot.Internal;

namespace TipBot
{
    public sealed partial class TipBotEngine
    {
        public BalanceResult GetBalances(string twitchUserId)
        {
            string id = Guard.TwitchId(twitchUserId);
            return _database.Read(connection =>
            {
                int dailyCap = GetAdminSettings(connection).DailyCap;
                UserRecord user = UserStore.FindById(connection, id);
                if (user == null) return new BalanceResult { Exists = false, TwitchUserId = id, DailyCap = dailyCap };
                return new BalanceResult
                {
                    Exists = true,
                    TwitchUserId = user.TwitchUserId,
                    Login = user.Login,
                    DisplayName = user.DisplayName,
                    FreeBalance = user.FreeBalance,
                    PaidBalance = user.PaidBalance,
                    DailyCap = dailyCap
                };
            });
        }

        public BalanceTargetResult GetBalancesByTarget(string targetName)
        {
            string normalized = Guard.NormalizeName(targetName);
            return _database.Read(connection =>
            {
                List<UserRecord> matches = UserStore.FindByNormalizedName(connection, normalized);
                if (matches.Count == 0) return new BalanceTargetResult { Outcome = BalanceTargetOutcome.UnknownUser };
                if (matches.Count > 1) return new BalanceTargetResult { Outcome = BalanceTargetOutcome.AmbiguousUser };
                UserRecord user = matches[0];
                return new BalanceTargetResult
                {
                    Outcome = BalanceTargetOutcome.Success,
                    TwitchUserId = user.TwitchUserId,
                    Login = user.Login,
                    DisplayName = user.DisplayName,
                    FreeBalance = user.FreeBalance,
                    PaidBalance = user.PaidBalance,
                    DailyCap = GetAdminSettings(connection).DailyCap
                };
            });
        }

        public enum BalanceTargetOutcome
        {
            Success,
            UnknownUser,
            AmbiguousUser
        }

        public sealed class BalanceTargetResult
        {
            public BalanceTargetOutcome Outcome { get; set; }
            public string TwitchUserId { get; set; }
            public string Login { get; set; }
            public string DisplayName { get; set; }
            public long FreeBalance { get; set; }
            public long PaidBalance { get; set; }
            public int DailyCap { get; set; }
        }

        private static void InsertDailyGrant(SQLiteConnection connection, string userId, string localDate,
            string grantType, int granted, string nowUtc)
        {
            SqliteDatabase.Execute(connection, @"
INSERT INTO daily_grants(twitch_user_id, local_date, grant_type, free_granted, created_utc)
VALUES ($user, $date, $type, $granted, $now);",
                SqliteDatabase.Parameter("$user", userId), SqliteDatabase.Parameter("$date", localDate),
                SqliteDatabase.Parameter("$type", grantType), SqliteDatabase.Parameter("$granted", granted),
                SqliteDatabase.Parameter("$now", nowUtc));
        }
    }
}
