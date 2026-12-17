using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using TipBot.Internal;

namespace TipBot
{
    public sealed class UserTipBlockRequest
    {
        public string RequestId { get; set; }
        public string TwitchUserId { get; set; }
        public string TargetName { get; set; }
        public bool Blocked { get; set; }
    }

    [DataContract]
    public sealed class UserTipBlockResult
    {
        [DataMember(Order = 1)] public UserTipBlockOutcome Outcome { get; set; }
        [DataMember(Order = 2)] public bool IsDuplicate { get; set; }
        [DataMember(Order = 3)] public string TwitchUserId { get; set; }
        [DataMember(Order = 4)] public string Login { get; set; }
        [DataMember(Order = 5)] public string TargetDisplayName { get; set; }
        [DataMember(Order = 6)] public long FreeBalance { get; set; }
        [DataMember(Order = 7)] public long PaidBalance { get; set; }
        [DataMember(Order = 8)] public string Note { get; set; }
        [DataMember(Order = 9)] public bool TipBlocked { get; set; }
    }

    public enum UserTipBlockOutcome
    {
        Success,
        UnknownUser,
        AmbiguousUser
    }

    public sealed partial class TipBotEngine
    {
        public UserTipBlockResult SetUserTipBlocked(UserTipBlockRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            string requestId = Guard.Required(request.RequestId, "RequestId");
            bool hasUserId = !string.IsNullOrWhiteSpace(request.TwitchUserId);
            bool hasTargetName = !string.IsNullOrWhiteSpace(request.TargetName);
            if (hasUserId == hasTargetName)
                throw new ArgumentException("Exactly one of TwitchUserId or TargetName is required.");

            string userId = null;
            string normalizedName = null;
            if (hasUserId)
            {
                userId = Guard.TwitchId(request.TwitchUserId);
                foreach (char c in userId)
                    if (c < '0' || c > '9') throw new ArgumentException("TwitchUserId must be numeric.", "TwitchUserId");
            }
            else
            {
                normalizedName = Guard.NormalizeName(request.TargetName);
            }
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);

            return _database.Write(connection =>
            {
                UserTipBlockResult duplicate;
                if (EventStore.TryGet(connection, SqliteDatabase.UserTipBlockEvent, requestId, out duplicate))
                {
                    duplicate.IsDuplicate = true;
                    return duplicate;
                }

                UserRecord user;
                if (userId != null)
                {
                    user = UserStore.FindById(connection, userId);
                }
                else
                {
                    List<UserRecord> matches = UserStore.FindByNormalizedName(connection, normalizedName);
                    if (matches.Count > 1)
                    {
                        var ambiguous = new UserTipBlockResult
                        {
                            Outcome = UserTipBlockOutcome.AmbiguousUser,
                            TipBlocked = request.Blocked
                        };
                        EventStore.Save(connection, SqliteDatabase.UserTipBlockEvent, requestId, ambiguous, nowUtc);
                        return ambiguous;
                    }
                    user = matches.Count == 1 ? matches[0] : null;
                }

                UserTipBlockResult result;
                if (user == null)
                {
                    result = new UserTipBlockResult
                    {
                        Outcome = UserTipBlockOutcome.UnknownUser,
                        TwitchUserId = userId,
                        TipBlocked = request.Blocked
                    };
                }
                else
                {
                    if (user.TipBlocked != request.Blocked)
                    {
                        UserStore.UpdateTipBlocked(connection, user.TwitchUserId, request.Blocked, nowUtc);
                        user.TipBlocked = request.Blocked;
                    }
                    result = new UserTipBlockResult
                    {
                        Outcome = UserTipBlockOutcome.Success,
                        TwitchUserId = user.TwitchUserId,
                        Login = user.Login,
                        TargetDisplayName = user.DisplayName,
                        FreeBalance = user.FreeBalance,
                        PaidBalance = user.PaidBalance,
                        Note = user.Note,
                        TipBlocked = user.TipBlocked
                    };
                }

                EventStore.Save(connection, SqliteDatabase.UserTipBlockEvent, requestId, result, nowUtc);
                return result;
            });
        }
    }
}
