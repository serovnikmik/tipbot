using System;
using System.Runtime.Serialization;

namespace TipBot
{
    public sealed class EnsureUserRequest
    {
        public string TwitchUserId { get; set; }
        public string Login { get; set; }
        public string DisplayName { get; set; }
        public string ChatColor { get; set; }
        public bool IsLive { get; set; }
    }

    public sealed class ChatMessageRequest
    {
        public string EventId { get; set; }
        public string TwitchUserId { get; set; }
        public string Login { get; set; }
        public string DisplayName { get; set; }
        public string ChatColor { get; set; }
        public bool IsLive { get; set; }
    }

    public sealed class TipRequest
    {
        public string EventId { get; set; }
        public string TwitchUserId { get; set; }
        public string ChatColor { get; set; }
    }

    public sealed class DonationRequest
    {
        public string DonationAlertsId { get; set; }
        public string DonorName { get; set; }
        public decimal AmountRub { get; set; }
        public string Message { get; set; }
        public string CreatedUtc { get; set; }
    }

    public sealed class AdminGrantRequest
    {
        public string EventId { get; set; }
        public string TargetName { get; set; }
        public int Amount { get; set; }
    }

    public sealed class OutboxClaimRequest
    {
        public int Limit { get; set; }
        public TimeSpan LeaseDuration { get; set; }

        public OutboxClaimRequest()
        {
            Limit = 1;
            LeaseDuration = TimeSpan.FromMinutes(1);
        }
    }

    public enum ChatOutcome
    {
        Created,
        DailyGranted,
        DailyCapReached,
        AlreadyProcessed,
        Offline
    }

    public enum BalanceKind
    {
        None,
        Free,
        Paid
    }

    public enum TipOutcome
    {
        Success,
        UserNotFound,
        NoBalance,
        Paused,
        Blocked
    }

    public enum DonationOutcome
    {
        Credited,
        AmountBelowUnit,
        KeywordNotFound,
        UnknownUser,
        AmbiguousUser
    }

    public enum AdminGrantOutcome
    {
        Success,
        UnknownUser,
        AmbiguousUser
    }

    public enum OutboxStatus
    {
        Pending,
        Claimed,
        Acknowledged,
        DeadLettered
    }

    public enum OutboxOperationStatus
    {
        Applied,
        NotFound,
        ClaimMismatch,
        AlreadyAcknowledged,
        AlreadyDeadLettered
    }
}
