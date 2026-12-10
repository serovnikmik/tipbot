using System;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class AvatarSessionTests : TestBase
    {
        [Test]
        public void SessionStartsReusesEndsAndPreservesStoredMetadata()
        {
            AvatarSessionInfo empty = Engine.GetAvatarSession();
            Assert.IsNotNull(empty);
            Assert.IsFalse(empty.Active);
            Assert.IsTrue(string.IsNullOrEmpty(empty.SessionId));

            AvatarSessionInfo started = Engine.StartAvatarSession();
            Assert.IsTrue(started.Active);
            Assert.AreEqual("2026-01-01T20:00:00.0000000Z", started.StartedUtc);
            Assert.DoesNotThrow(() => Guid.Parse(started.SessionId));

            AvatarSessionInfo current = Engine.GetAvatarSession();
            Assert.AreEqual(started.SessionId, current.SessionId);
            Assert.AreEqual(started.StartedUtc, current.StartedUtc);
            Assert.IsTrue(current.Active);
            AvatarSessionInfo reused = Engine.StartAvatarSession();
            Assert.AreEqual(started.SessionId, reused.SessionId);
            Assert.AreEqual(started.StartedUtc, reused.StartedUtc);

            Engine = CreateEngine();
            Assert.AreEqual(started.SessionId, Engine.GetAvatarSession().SessionId);
            Clock.UtcNow = Clock.UtcNow.AddMinutes(1);
            Engine.EndAvatarSession();

            AvatarSessionInfo ended = Engine.GetAvatarSession();
            Assert.IsFalse(ended.Active);
            Assert.IsTrue(string.IsNullOrEmpty(ended.SessionId));
            Assert.AreEqual(started.SessionId, Scalar("SELECT value FROM app_state WHERE key = 'avatar_session_id';"));
            Assert.AreEqual(started.StartedUtc, Scalar("SELECT value FROM app_state WHERE key = 'avatar_session_started_utc';"));
            Assert.AreEqual("0", Scalar("SELECT value FROM app_state WHERE key = 'avatar_session_active';"));

            Engine.EndAvatarSession();
            AvatarSessionInfo restarted = Engine.StartAvatarSession();
            Assert.IsTrue(restarted.Active);
            Assert.AreNotEqual(started.SessionId, restarted.SessionId);
            Assert.AreEqual("2026-01-01T20:01:00.0000000Z", restarted.StartedUtc);
            Assert.AreEqual(restarted.SessionId, Engine.GetAvatarSession().SessionId);
        }
    }
}
