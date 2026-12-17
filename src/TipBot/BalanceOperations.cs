using System;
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
