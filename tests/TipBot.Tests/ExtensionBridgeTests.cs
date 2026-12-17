using System;
using System.Net.WebSockets;
using System.Runtime.Serialization.Json;
using System.Text;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class ExtensionBridgeTests
    {
        private const string ChannelId = "123456";
        private const string RequestId = "01234567-89ab-4def-8123-456789abcdef";

        [Test]
        public void CommandRoundTripUsesExactWireContract()
        {
            byte[] json = Encoding.UTF8.GetBytes(
                "{\"type\":\"consume_tip\",\"requestId\":\"" + RequestId
                + "\",\"channelId\":\"" + ChannelId + "\",\"viewerId\":\"7890\"}");

            ExtensionTipCommand command;
            Assert.IsTrue(ExtensionBridge.TryParseCommand(json, ChannelId, out command));
            Assert.AreEqual("consume_tip", command.Type);
            Assert.AreEqual(RequestId, command.RequestId);
            Assert.AreEqual(ChannelId, command.ChannelId);
            Assert.AreEqual("7890", command.ViewerId);
        }

        [Test]
        public void InvalidCommandsAreIgnoredWithoutThrowing()
        {
            string[] invalid = {
                "", "null", "{not-json", "{}",
                "{\"type\":\"other\",\"requestId\":\"" + RequestId + "\",\"channelId\":\"" + ChannelId + "\",\"viewerId\":\"7890\"}",
                "{\"type\":\"consume_tip\",\"requestId\":\"short\",\"channelId\":\"" + ChannelId + "\",\"viewerId\":\"7890\"}",
                "{\"type\":\"consume_tip\",\"requestId\":\"" + RequestId + "\",\"channelId\":\"other\",\"viewerId\":\"7890\"}",
                "{\"type\":\"consume_tip\",\"requestId\":\"" + RequestId + "\",\"channelId\":\"" + ChannelId + "\",\"viewerId\":\"viewer-name\"}"
            };
            foreach (string value in invalid)
            {
                ExtensionTipCommand command;
                Assert.IsFalse(ExtensionBridge.TryParseCommand(Encoding.UTF8.GetBytes(value), ChannelId, out command), value);
                Assert.IsNull(command);
            }

            ExtensionTipCommand ignored;
            Assert.IsFalse(ExtensionBridge.TryParseCommand(new byte[] { 0xff, 0xfe, 0xfa }, ChannelId, out ignored));
            Assert.IsFalse(ExtensionBridge.TryParseCommand(new byte[ExtensionBridge.MaxMessageBytes + 1], ChannelId, out ignored));
        }

        [Test]
        public void FragmentedTextIsBoundedAndInvalidMessagesAreDrained()
        {
            byte[] json = Encoding.UTF8.GetBytes(
                "{\"type\":\"consume_tip\",\"requestId\":\"" + RequestId
                + "\",\"channelId\":\"" + ChannelId + "\",\"viewerId\":\"7890\"}");
            var buffer = new ExtensionMessageBuffer();
            byte[] content;
            Assert.AreEqual(ExtensionMessageStatus.Incomplete, buffer.Add(WebSocketMessageType.Text,
                new ArraySegment<byte>(json, 0, 17), false, out content));
            Assert.AreEqual(ExtensionMessageStatus.Text, buffer.Add(WebSocketMessageType.Text,
                new ArraySegment<byte>(json, 17, json.Length - 17), true, out content));
            ExtensionTipCommand command;
            Assert.IsTrue(ExtensionBridge.TryParseCommand(content, ChannelId, out command));

            Assert.AreEqual(ExtensionMessageStatus.Incomplete, buffer.Add(WebSocketMessageType.Binary,
                new ArraySegment<byte>(new byte[32]), false, out content));
            Assert.AreEqual(ExtensionMessageStatus.Invalid, buffer.Add(WebSocketMessageType.Binary,
                new ArraySegment<byte>(new byte[ExtensionBridge.MaxMessageBytes * 2]), true, out content));

            byte[] maximum = new byte[ExtensionBridge.MaxMessageBytes];
            Assert.AreEqual(ExtensionMessageStatus.Incomplete, buffer.Add(WebSocketMessageType.Text,
                new ArraySegment<byte>(maximum), false, out content));
            Assert.AreEqual(ExtensionMessageStatus.Invalid, buffer.Add(WebSocketMessageType.Text,
                new ArraySegment<byte>(new byte[1]), true, out content));

            // A rejected message does not poison the next message on the same connection.
            Assert.AreEqual(ExtensionMessageStatus.Text, buffer.Add(WebSocketMessageType.Text,
                new ArraySegment<byte>(json), true, out content));
            Assert.IsTrue(ExtensionBridge.TryParseCommand(content, ChannelId, out command));
        }

        [Test]
        public void ResultSerializationUsesStringBalancesAndOutbox()
        {
            var result = new ExtensionTipResult
            {
                RequestId = RequestId,
                Outcome = "success",
                IsDuplicate = false,
                FreeBalance = "2",
                PaidBalance = "3",
                SpentBalance = "free",
                OutboxId = "42"
            };
            byte[] payload = ExtensionBridge.SerializeResult(result);
            string json = Encoding.UTF8.GetString(payload);
            StringAssert.Contains("\"type\":\"tip_result\"", json);
            StringAssert.Contains("\"freeBalance\":\"2\"", json);
            StringAssert.Contains("\"paidBalance\":\"3\"", json);
            StringAssert.Contains("\"spentBalance\":\"free\"", json);
            StringAssert.Contains("\"outboxId\":\"42\"", json);

            using (var stream = new System.IO.MemoryStream(payload))
            {
                var copy = (ExtensionTipResult)new DataContractJsonSerializer(
                    typeof(ExtensionTipResult)).ReadObject(stream);
                Assert.AreEqual("2", copy.FreeBalance);
                Assert.AreEqual("3", copy.PaidBalance);
                Assert.AreEqual("42", copy.OutboxId);
            }

            ExtensionTipResult error = ExtensionTipResult.Error(RequestId);
            Assert.AreEqual("error", error.Outcome);
            Assert.AreEqual("none", error.SpentBalance);
            Assert.AreEqual("", error.OutboxId);
        }

        [Test]
        public void ConstructorRequiresWssButDoesNotConnectUntilStart()
        {
            Func<object, object> handler = value => ExtensionTipResult.Error("request");
            Assert.Throws<ArgumentException>(() => new ExtensionBridge(
                new Uri("ws://example.invalid/ws/tipbot"), ChannelId, "placeholder", handler, null));
            Assert.Throws<ArgumentException>(() => new ExtensionBridge(
                new Uri("https://example.invalid/ws/tipbot"), ChannelId, "placeholder", handler, null));
            using (new ExtensionBridge(new Uri("wss://example.invalid/ws/tipbot"),
                ChannelId, "placeholder", handler, null)) { }
            using (new ExtensionBridge(new Uri("wss://example.invalid/ws/tipbot"),
                ChannelId, "placeholder", handler, null, () => false, (request, data) => "{}")) { }
        }
    }
}
