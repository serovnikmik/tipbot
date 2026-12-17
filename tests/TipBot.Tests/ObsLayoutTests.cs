using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class ObsLayoutTests
    {
        private const long InitialRevision = 1760000000000;

        private sealed class ObsFake
        {
            internal bool Connected = true;
            internal bool Throw;
            internal string Video = "{\"baseWidth\":1920,\"baseHeight\":1080}";
            internal string Scene = "{\"currentProgramSceneName\":\"Main\"}";
            internal string Items = "{\"sceneItems\":["
                + "{\"sceneItemId\":7,\"sourceName\":\"Other\",\"inputKind\":\"image_source\"},"
                + "{\"sceneItemId\":9,\"sourceName\":\"TipButton\",\"inputKind\":\"browser_source\",\"isGroup\":false}]}";
            internal string Transform = ValidTransform();
            internal readonly List<string> Calls = new List<string>();

            internal string Raw(string requestType, string data)
            {
                Calls.Add(requestType + "|" + data);
                if (Throw) throw new InvalidOperationException("OBS unavailable");
                switch (requestType)
                {
                    case "GetVideoSettings": return Video;
                    case "GetCurrentProgramScene": return Scene;
                    case "GetSceneItemList": return Items;
                    case "GetSceneItemTransform": return Transform;
                    default: throw new ArgumentOutOfRangeException("requestType");
                }
            }

            internal static string ValidTransform()
            {
                return "{\"sceneItemTransform\":{"
                    + "\"alignment\":5,\"boundsType\":\"OBS_BOUNDS_NONE\","
                    + "\"cropBottom\":0,\"cropLeft\":0,\"cropRight\":0,\"cropTop\":0,"
                    + "\"positionX\":40,\"positionY\":6,\"rotation\":0,"
                    + "\"scaleX\":1,\"scaleY\":1,\"width\":112,\"height\":50}}";
            }
        }

        private static ObsLayoutReader Reader(ObsFake obs, FakeClock clock = null)
        {
            return new ObsLayoutReader(() => obs.Connected, obs.Raw,
                clock ?? new FakeClock(DateTimeOffset.FromUnixTimeMilliseconds(InitialRevision)));
        }

        [Test]
        public void RawDtosAndRequestsProduceNormalizedRenderedGeometry()
        {
            var obs = new ObsFake();
            obs.Scene = "{\"currentProgramSceneName\":\"Main \\\"Scene\\\"\"}";
            ObsLayoutReader reader = Reader(obs);

            Assert.IsTrue(reader.TryUpdate());
            ExtensionLayout layout = reader.Current;
            Assert.IsNotNull(layout);
            Assert.AreEqual("layout", layout.Type);
            Assert.AreEqual(0.020833333333, layout.X, 1e-12);
            Assert.AreEqual(0.005555555556, layout.Y, 1e-12);
            Assert.AreEqual(0.058333333333, layout.Width, 1e-12);
            Assert.AreEqual(0.046296296296, layout.Height, 1e-12);
            Assert.AreEqual(InitialRevision, layout.Revision);
            CollectionAssert.AreEqual(new[] { "GetVideoSettings", "GetCurrentProgramScene",
                "GetSceneItemList", "GetSceneItemTransform" }, obs.Calls.Select(c => c.Split('|')[0]));
            StringAssert.Contains("\\\"Scene\\\"", obs.Calls[2]);
            StringAssert.Contains("\"sceneItemId\":9", obs.Calls[3]);
        }

        [Test]
        public void CanonicalGeometryControlsRevisionAndReconnectRetainsSnapshot()
        {
            var obs = new ObsFake();
            var clock = new FakeClock(DateTimeOffset.FromUnixTimeMilliseconds(InitialRevision));
            ObsLayoutReader reader = Reader(obs, clock);
            Assert.IsTrue(reader.TryUpdate());
            long first = reader.Current.Revision;

            obs.Transform = ObsFake.ValidTransform().Replace("\"positionX\":40", "\"positionX\":40.000000000001")
                .Replace("\"width\":112", "\"width\":111.99999999999");
            Assert.IsFalse(reader.TryUpdate());
            Assert.AreEqual(first, reader.Current.Revision);

            obs.Transform = ObsFake.ValidTransform().Replace("\"positionX\":40", "\"positionX\":80");
            Assert.IsTrue(reader.TryUpdate());
            Assert.AreEqual(first + 1, reader.Current.Revision, "Same-millisecond changes must still increase revision.");
            Assert.AreEqual(0.041666666667, reader.Current.X, 1e-12);

            clock.UtcNow = DateTimeOffset.FromUnixTimeMilliseconds(InitialRevision + 10000);
            obs.Transform = ObsFake.ValidTransform().Replace("\"positionY\":6", "\"positionY\":20");
            Assert.IsTrue(reader.TryUpdate());
            Assert.AreEqual(InitialRevision + 10000, reader.Current.Revision);
        }

        [TestCase("null", true)]
        [TestCase("false", true)]
        [TestCase(null, true)]
        [TestCase("true", false)]
        public void Obs29NullableIsGroupAcceptsOrdinaryInputsAndRejectsOnlyGroups(
            string isGroupValue, bool expectedAccepted)
        {
            var obs = new ObsFake();
            string isGroup = isGroupValue == null ? "" : ",\"isGroup\":" + isGroupValue;
            obs.Items = "{\"sceneItems\":[{\"sceneItemId\":9,\"sourceName\":\"TipButton\","
                + "\"inputKind\":\"browser_source\"" + isGroup + "}]}";
            ObsLayoutReader reader = Reader(obs);

            Assert.AreEqual(expectedAccepted, reader.TryUpdate());
            if (!expectedAccepted)
            {
                Assert.IsNull(reader.Current);
                return;
            }
            Assert.IsNotNull(reader.Current);
            Assert.AreEqual(0.020833333333, reader.Current.X, 1e-12);
            Assert.AreEqual(0.005555555556, reader.Current.Y, 1e-12);
            Assert.AreEqual(0.058333333333, reader.Current.Width, 1e-12);
            Assert.AreEqual(0.046296296296, reader.Current.Height, 1e-12);
            Assert.AreEqual(InitialRevision, reader.Current.Revision);
        }

        [Test]
        public void EveryInvalidSnapshotPreservesLastValidLayout()
        {
            var obs = new ObsFake();
            ObsLayoutReader reader = Reader(obs);
            Assert.IsTrue(reader.TryUpdate());
            ExtensionLayout valid = reader.Current;
            var invalid = new List<Action>
            {
                () => obs.Video = "{}",
                () => obs.Video = "{\"baseWidth\":0,\"baseHeight\":1080}",
                () => obs.Video = "{\"baseWidth\":NaN,\"baseHeight\":1080}",
                () => obs.Video = "{\"baseWidth\":1920}",
                () => obs.Video = "{not-json",
                () => obs.Items = "{\"sceneItems\":[]}",
                () => obs.Items = "{\"sceneItems\":[{\"sceneItemId\":9,\"sourceName\":\"TipButton\",\"inputKind\":\"image_source\"}]}",
                () => obs.Items = "{\"sceneItems\":[{\"sceneItemId\":9,\"sourceName\":\"TipButton\",\"inputKind\":\"browser_source\",\"isGroup\":true}]}",
                () => obs.Items = "{\"sceneItems\":[{\"sceneItemId\":9,\"sourceName\":\"TipButton\",\"inputKind\":\"browser_source\"},"
                    + "{\"sceneItemId\":10,\"sourceName\":\"TipButton\",\"inputKind\":\"browser_source\"}]}",
                () => obs.Transform = ObsFake.ValidTransform().Replace("\"alignment\":5", "\"alignment\":1"),
                () => obs.Transform = ObsFake.ValidTransform().Replace("\"rotation\":0", "\"rotation\":0.001"),
                () => obs.Transform = ObsFake.ValidTransform().Replace("\"cropTop\":0", "\"cropTop\":1"),
                () => obs.Transform = ObsFake.ValidTransform().Replace("OBS_BOUNDS_NONE", "OBS_BOUNDS_SCALE_INNER"),
                () => obs.Transform = ObsFake.ValidTransform().Replace("\"scaleX\":1", "\"scaleX\":-1"),
                () => obs.Transform = ObsFake.ValidTransform().Replace("\"scaleY\":1", "\"scaleY\":0"),
                () => obs.Transform = ObsFake.ValidTransform().Replace("\"positionX\":40", "\"positionX\":-1"),
                () => obs.Transform = ObsFake.ValidTransform().Replace("\"positionX\":40", "\"positionX\":1900"),
                () => obs.Transform = ObsFake.ValidTransform().Replace("\"positionY\":6", "\"positionY\":1070"),
                () => obs.Transform = ObsFake.ValidTransform().Replace("\"width\":112", "\"width\":0"),
                () => obs.Transform = ObsFake.ValidTransform().Replace("\"width\":112", "\"width\":NaN"),
                () => obs.Transform = ObsFake.ValidTransform().Replace("\"height\":50", "\"height\":Infinity"),
                () => obs.Transform = "{\"sceneItemTransform\":{}}",
            };
            foreach (Action invalidate in invalid)
            {
                obs.Video = "{\"baseWidth\":1920,\"baseHeight\":1080}";
                obs.Items = "{\"sceneItems\":[{\"sceneItemId\":9,\"sourceName\":\"TipButton\",\"inputKind\":\"browser_source\"}]}";
                obs.Transform = ObsFake.ValidTransform();
                invalidate();
                Assert.IsFalse(reader.TryUpdate());
                Assert.AreSame(valid, reader.Current);
            }

            obs.Video = "{\"baseWidth\":1920,\"baseHeight\":1080}";
            obs.Items = "{\"sceneItems\":[{\"sceneItemId\":9,\"sourceName\":\"TipButton\",\"inputKind\":\"browser_source\"}]}";
            obs.Transform = ObsFake.ValidTransform();
            Assert.IsFalse(reader.TryUpdate(), "Recovery to identical geometry must not churn revision.");
            Assert.AreSame(valid, reader.Current);

            obs.Connected = false;
            obs.Transform = ObsFake.ValidTransform().Replace("\"positionX\":40", "\"positionX\":100");
            Assert.IsFalse(reader.TryUpdate());
            Assert.AreSame(valid, reader.Current);
            obs.Connected = true;
            obs.Throw = true;
            Assert.IsFalse(reader.TryUpdate());
            Assert.AreSame(valid, reader.Current);
        }

        [Test]
        public void NoValidSnapshotPublishesNothing()
        {
            var obs = new ObsFake { Items = "{\"sceneItems\":[]}" };
            ObsLayoutReader reader = Reader(obs);
            Assert.IsFalse(reader.TryUpdate());
            Assert.IsNull(reader.Current);
            string json = Encoding.UTF8.GetString(ExtensionBridge.SerializeLayout(
                new ExtensionLayout(0, 0, 0.5, 0.25, 42)));
            StringAssert.Contains("\"type\":\"layout\"", json);
            StringAssert.Contains("\"x\":0", json);
            StringAssert.Contains("\"width\":0.5", json);
            StringAssert.Contains("\"revision\":42", json);
            StringAssert.DoesNotContain("\"revision\":\"42\"", json);
        }

        [Test]
        public void BlockedRawCallTimesOutWithoutOverlappingOrStallingTipAndDispose()
        {
            var rawStarted = new ManualResetEventSlim(false);
            var releaseRaw = new ManualResetEventSlim(false);
            int rawCalls = 0;
            var logs = new List<string>();
            var reader = new ObsLayoutReader(() => true, (requestType, data) =>
            {
                Interlocked.Increment(ref rawCalls);
                rawStarted.Set();
                releaseRaw.Wait();
                return "{\"secret\":\"raw-response-must-not-be-logged\"}";
            }, new FakeClock(DateTimeOffset.FromUnixTimeMilliseconds(InitialRevision)));
            Func<object, object> handler = value =>
            {
                var command = (ExtensionTipCommand)value;
                return new ExtensionTipResult
                {
                    RequestId = command.RequestId,
                    Outcome = "success",
                    FreeBalance = "2",
                    PaidBalance = "3",
                    SpentBalance = "free",
                    OutboxId = "42"
                };
            };
            var bridge = new ExtensionBridge(new Uri("wss://example.invalid/ws/tipbot"), "123456",
                "placeholder", handler, logs.Add, reader);
            Func<byte[], CancellationToken, Task> send = (bytes, token) => Task.CompletedTask;
            try
            {
                Task firstPoll = bridge.PollObsLayoutForTests(send);
                Assert.IsTrue(rawStarted.Wait(2000), "OBS raw stub did not start.");
                Assert.IsTrue(firstPoll.Wait(2000), "OBS poll did not observe its bounded timeout.");
                for (int i = 0; i < 3; i++)
                {
                    Task poll = bridge.PollObsLayoutForTests(send);
                    Assert.IsTrue(poll.Wait(2000), "An abandoned OBS call stalled a later poll.");
                }
                Assert.AreEqual(1, rawCalls, "A second OBS raw call overlapped the abandoned call.");

                string tipPayload = null;
                var command = new ExtensionTipCommand
                {
                    Type = "consume_tip",
                    RequestId = "01234567-89ab-4def-8123-456789abcdef",
                    ChannelId = "123456",
                    ViewerId = "7890"
                };
                Task tip = bridge.HandleCommandForTests(command, (bytes, token) =>
                {
                    tipPayload = Encoding.UTF8.GetString(bytes);
                    return Task.CompletedTask;
                });
                Assert.IsTrue(tip.Wait(2000), "A blocked OBS raw call stalled tip_result.");
                StringAssert.Contains("\"type\":\"tip_result\"", tipPayload);
                StringAssert.Contains("\"outboxId\":\"42\"", tipPayload);
                Assert.AreEqual(1, rawCalls);

                Task pendingPoll = bridge.PollObsLayoutForTests(send);
                var disposeWatch = Stopwatch.StartNew();
                Task dispose = Task.Run(() => bridge.Dispose());
                Assert.IsTrue(dispose.Wait(2000), "Dispose awaited the abandoned OBS raw call.");
                Assert.IsTrue(pendingPoll.Wait(2000), "Dispose did not cancel the bounded poll wait.");
                disposeWatch.Stop();
                Assert.Less(disposeWatch.ElapsedMilliseconds, 2000);
                Assert.AreEqual(1, rawCalls);
                CollectionAssert.IsEmpty(logs, "OBS timeout/raw content must not be logged.");
            }
            finally
            {
                releaseRaw.Set();
                bridge.Dispose();
                rawStarted.Dispose();
                releaseRaw.Dispose();
            }
        }

        [Test]
        public void BridgeSendsChangesAndCachedReconnectSnapshotThroughSerializedSendLock()
        {
            var obs = new ObsFake();
            var clock = new FakeClock(DateTimeOffset.FromUnixTimeMilliseconds(InitialRevision));
            var reader = Reader(obs, clock);
            var sent = new List<string>();
            int active = 0;
            int maximumActive = 0;
            Func<byte[], CancellationToken, Task> send = async (bytes, token) =>
            {
                int current = Interlocked.Increment(ref active);
                maximumActive = Math.Max(maximumActive, current);
                sent.Add(Encoding.UTF8.GetString(bytes));
                await Task.Delay(15, token);
                Interlocked.Decrement(ref active);
            };
            var bridge = new ExtensionBridge(new Uri("wss://example.invalid/ws/tipbot"), "123456",
                "placeholder", value => ExtensionTipResult.Error("request"), null, reader);
            try
            {
                bridge.PollObsLayoutForTests(send).GetAwaiter().GetResult();
                Assert.AreEqual(1, sent.Count);
                bridge.PollObsLayoutForTests(send).GetAwaiter().GetResult();
                Assert.AreEqual(1, sent.Count, "Unchanged OBS polls must not resend or increment revision.");

                bridge.SendCachedLayoutForTests(send).GetAwaiter().GetResult();
                Assert.AreEqual(2, sent.Count, "Reconnect must resend the cached snapshot.");
                Assert.AreEqual(sent[0], sent[1]);
                long revision = reader.Current.Revision;

                obs.Items = "{\"sceneItems\":[]}";
                bridge.PollObsLayoutForTests(send).GetAwaiter().GetResult();
                Assert.AreEqual(2, sent.Count);
                Assert.AreEqual(revision, reader.Current.Revision);

                obs.Items = "{\"sceneItems\":[{\"sceneItemId\":9,\"sourceName\":\"TipButton\",\"inputKind\":\"browser_source\"}]}";
                obs.Transform = ObsFake.ValidTransform().Replace("\"positionX\":40", "\"positionX\":80");
                bridge.PollObsLayoutForTests(send).GetAwaiter().GetResult();
                Assert.AreEqual(3, sent.Count);
                Assert.Greater(reader.Current.Revision, revision);

                sent.Clear();
                Task first = bridge.SendCachedLayoutForTests(send);
                Task second = bridge.SendCachedLayoutForTests(send);
                Task.WaitAll(first, second);
                Assert.AreEqual(2, sent.Count);
                Assert.AreEqual(1, maximumActive, "Layout sends must share the same serialized send lock.");
            }
            finally
            {
                bridge.Dispose();
            }

            int afterDispose = sent.Count;
            bridge.SendCachedLayoutForTests(send).GetAwaiter().GetResult();
            bridge.PollObsLayoutForTests(send).GetAwaiter().GetResult();
            Assert.AreEqual(afterDispose, sent.Count);
        }
    }
}
