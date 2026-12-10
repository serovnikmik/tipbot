using System;

namespace TipBot
{
    /// <summary>Supplies time to the core; the library never creates worker threads.</summary>
    public interface IClock
    {
        DateTimeOffset UtcNow { get; }
    }

    public sealed class SystemClock : IClock
    {
        public static readonly SystemClock Instance = new SystemClock();
        private SystemClock() { }
        public DateTimeOffset UtcNow { get { return DateTimeOffset.UtcNow; } }
    }
}
