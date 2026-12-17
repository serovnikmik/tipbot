using System.Runtime.Serialization;

namespace TipBot
{
    [DataContract]
    public sealed class ChatResult
    {
        [DataMember(Order = 1)] public ChatOutcome Outcome { get; set; }
        [DataMember(Order = 2)] public bool IsDuplicate { get; set; }
        [DataMember(Order = 3)] public string TwitchUserId { get; set; }
        [DataMember(Order = 4)] public string LocalDate { get; set; }
        [DataMember(Order = 5)] public int FreeGranted { get; set; }
        [DataMember(Order = 6)] public long FreeBalance { get; set; }
        [DataMember(Order = 7)] public long PaidBalance { get; set; }
    }

    public sealed class BalanceResult
    {
        public bool Exists { get; set; }
        public string TwitchUserId { get; set; }
        public string Login { get; set; }
        public string DisplayName { get; set; }
        public long FreeBalance { get; set; }
        public long PaidBalance { get; set; }
        public int DailyCap { get; set; }
    }

    [DataContract]
    public sealed class TipResult
    {
        [DataMember(Order = 1)] public TipOutcome Outcome { get; set; }
        [DataMember(Order = 2)] public bool IsDuplicate { get; set; }
        [DataMember(Order = 3)] public string TwitchUserId { get; set; }
        [DataMember(Order = 4)] public BalanceKind SpentBalance { get; set; }
        [DataMember(Order = 5)] public long FreeBalance { get; set; }
        [DataMember(Order = 6)] public long PaidBalance { get; set; }
        [DataMember(Order = 7)] public long? OutboxId { get; set; }
        [DataMember(Order = 8)] public string AlertText { get; set; }
    }

    [DataContract]
    public sealed class AdminGrantResult
    {
        [DataMember(Order = 1)] public AdminGrantOutcome Outcome { get; set; }
        [DataMember(Order = 2)] public bool IsDuplicate { get; set; }
        [DataMember(Order = 3)] public string TwitchUserId { get; set; }
        [DataMember(Order = 4)] public string TargetDisplayName { get; set; }
        [DataMember(Order = 5)] public int Amount { get; set; }
        [DataMember(Order = 6)] public long FreeBalance { get; set; }
        [DataMember(Order = 7)] public long PaidBalance { get; set; }
        [DataMember(Order = 8)] public int DailyCap { get; set; }
    }

    [DataContract]
    public sealed class DonationResult
    {
        [DataMember(Order = 1)] public DonationOutcome Outcome { get; set; }
        [DataMember(Order = 2)] public bool IsDuplicate { get; set; }
        [DataMember(Order = 3)] public string DonationAlertsId { get; set; }
        [DataMember(Order = 4)] public string TwitchUserId { get; set; }
        [DataMember(Order = 5)] public long PaidTipsCredited { get; set; }
        [DataMember(Order = 6)] public long FreeBalance { get; set; }
        [DataMember(Order = 7)] public long PaidBalance { get; set; }
    }
}
