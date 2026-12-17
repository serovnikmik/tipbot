using System;
using System.Collections.Generic;
using System.Data.SQLite;
using TipBot.Internal;

namespace TipBot
{
    public sealed partial class TipBotEngine
    {
        public const int MaxAdminGrantAmount = 1000000;

        public AdminGrantResult AdminGrant(AdminGrantRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            string eventId = Guard.Required(request.EventId, "EventId");
            string targetName = Guard.Required(request.TargetName, "TargetName");
            if (request.Amount <= 0 || request.Amount > MaxAdminGrantAmount)
                throw new ArgumentOutOfRangeException("Amount", "Admin grant amount must be between 1 and 1000000.");
            string normalizedName = Guard.NormalizeName(targetName);
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);

            return _database.Write(connection =>
            {
                int dailyCap = GetAdminSettings(connection).DailyCap;
                AdminGrantResult duplicate;
                if (EventStore.TryGet(connection, SqliteDatabase.AdminGrantEvent, eventId, out duplicate))
                {
                    duplicate.IsDuplicate = true;
                    duplicate.DailyCap = dailyCap;
                    return duplicate;
                }

                AdminGrantResult result;
                List<UserRecord> matches = UserStore.FindByNormalizedName(connection, normalizedName);
                if (matches.Count != 1)
                {
                    result = new AdminGrantResult
                    {
                        Outcome = matches.Count == 0 ? AdminGrantOutcome.UnknownUser : AdminGrantOutcome.AmbiguousUser,
                        Amount = request.Amount
                    };
                }
                else
                {
                    UserRecord user = matches[0];
                    if (user.PaidBalance > long.MaxValue - request.Amount)
                        throw new OverflowException("Paid balance overflow.");
                    user.PaidBalance += request.Amount;
                    UserStore.UpdateBalances(connection, user.TwitchUserId, user.FreeBalance, user.PaidBalance, nowUtc);
                    EventStore.AddLedger(connection, user.TwitchUserId, SqliteDatabase.AdminGrantEvent, eventId,
                        0, request.Amount, "admin-grant", nowUtc);
                    result = new AdminGrantResult
                    {
                        Outcome = AdminGrantOutcome.Success,
                        TwitchUserId = user.TwitchUserId,
                        TargetDisplayName = user.DisplayName,
                        Amount = request.Amount,
                        FreeBalance = user.FreeBalance,
                        PaidBalance = user.PaidBalance
                    };
                }

                result.DailyCap = dailyCap;
                EventStore.Save(connection, SqliteDatabase.AdminGrantEvent, eventId, result, nowUtc);
                return result;
            });
        }
    }
}
