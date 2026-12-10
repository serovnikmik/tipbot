using System;
using System.Collections.Generic;

namespace TipBot
{
    public sealed class OutboxItem
    {
        public long OutboxId { get; set; }
        public string EventKey { get; set; }
        public string Kind { get; set; }
        public string Payload { get; set; }
        public OutboxStatus Status { get; set; }
        public int Attempts { get; set; }
        public DateTimeOffset CreatedUtc { get; set; }
        public DateTimeOffset AvailableUtc { get; set; }
        public Guid? ClaimToken { get; set; }
        public DateTimeOffset? ClaimUntilUtc { get; set; }
        public string LastError { get; set; }
        public string TwitchUserId { get; set; }
        public string UserColor { get; set; }
        public int? PaletteIndex { get; set; }
        public string Login { get; set; }
    }

    public sealed class OutboxClaimResult
    {
        public OutboxClaimResult()
        {
            Items = new List<OutboxItem>();
        }

        public List<OutboxItem> Items { get; private set; }
    }

    public sealed class OutboxOperationResult
    {
        public long OutboxId { get; set; }
        public OutboxOperationStatus Status { get; set; }
        public bool Success { get; set; }
    }

    public sealed class BackupResult
    {
        public string BackupPath { get; set; }
        public DateTimeOffset CreatedUtc { get; set; }
        public bool IntegrityCheckPassed { get; set; }
        public int DeletedBackups { get; set; }
    }
}
