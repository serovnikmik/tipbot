using System;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TipBot
{
    [DataContract]
    public sealed class ExtensionLocalSettings
    {
        [DataMember(Order = 1)] public bool enabled { get; set; }
        [DataMember(Order = 2)] public string ebsUrl { get; set; }
        [DataMember(Order = 3)] public string channelId { get; set; }
        [DataMember(Order = 4)] public string channelToken { get; set; }
    }

    public static class ExtensionConfiguration
    {
        public static ExtensionLocalSettings Load(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            {
                return (ExtensionLocalSettings)new DataContractJsonSerializer(
                    typeof(ExtensionLocalSettings)).ReadObject(stream);
            }
        }
    }

    [DataContract]
    public sealed class ExtensionTipCommand
    {
        [DataMember(Name = "type", Order = 1)] public string Type { get; set; }
        [DataMember(Name = "requestId", Order = 2)] public string RequestId { get; set; }
        [DataMember(Name = "channelId", Order = 3)] public string ChannelId { get; set; }
        [DataMember(Name = "viewerId", Order = 4)] public string ViewerId { get; set; }
    }

    [DataContract]
    public sealed class ExtensionTipResult
    {
        public ExtensionTipResult()
        {
            Type = "tip_result";
            RequestId = "";
            Outcome = "error";
            SpentBalance = "none";
            FreeBalance = "0";
            PaidBalance = "0";
            OutboxId = "";
        }

        [DataMember(Name = "type", Order = 1)] public string Type { get; set; }
        [DataMember(Name = "requestId", Order = 2)] public string RequestId { get; set; }
        [DataMember(Name = "outcome", Order = 3)] public string Outcome { get; set; }
        [DataMember(Name = "isDuplicate", Order = 4)] public bool IsDuplicate { get; set; }
        [DataMember(Name = "freeBalance", Order = 5)] public string FreeBalance { get; set; }
        [DataMember(Name = "paidBalance", Order = 6)] public string PaidBalance { get; set; }
        [DataMember(Name = "spentBalance", Order = 7)] public string SpentBalance { get; set; }
        [DataMember(Name = "outboxId", Order = 8)] public string OutboxId { get; set; }

        public static ExtensionTipResult Error(string requestId)
        {
            return new ExtensionTipResult { RequestId = requestId ?? "" };
        }
    }

    internal enum ExtensionMessageStatus
    {
        Incomplete,
        Text,
        Invalid
    }

    // Accumulates exactly one WebSocket message. Oversize and non-text messages
    // are drained without retaining further fragments, then ignored.
    internal sealed class ExtensionMessageBuffer
    {
        private readonly MemoryStream _content = new MemoryStream();
        private bool _invalid;

        internal ExtensionMessageStatus Add(WebSocketMessageType type, ArraySegment<byte> fragment,
            bool endOfMessage, out byte[] text)
        {
            text = null;
            if (!_invalid)
            {
                if (type != WebSocketMessageType.Text
                    || fragment.Count > ExtensionBridge.MaxMessageBytes - _content.Length)
                {
                    _invalid = true;
                    _content.SetLength(0);
                }
                else
                {
                    _content.Write(fragment.Array, fragment.Offset, fragment.Count);
                }
            }

            if (!endOfMessage) return ExtensionMessageStatus.Incomplete;
            ExtensionMessageStatus status = _invalid ? ExtensionMessageStatus.Invalid : ExtensionMessageStatus.Text;
            if (!_invalid) text = _content.ToArray();
            _content.SetLength(0);
            _invalid = false;
            return status;
        }
    }

    public sealed class ExtensionBridge : IDisposable
    {
        internal const int MaxMessageBytes = 64 * 1024;
        private const int ObsUpdateTimeoutMilliseconds = 250;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private readonly Uri _endpoint;
        private readonly string _channelId;
        private readonly string _channelToken;
        private readonly Func<object, object> _handler;
        private readonly Action<string> _log;
        private readonly ObsLayoutReader _obsLayout;
        private readonly object _sync = new object();
        private readonly CancellationTokenSource _dispose = new CancellationTokenSource();
        private readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);
        private ClientWebSocket _socket;
        private Task _worker;
        private Task<bool> _obsUpdate;
        private bool _disposed;

        public ExtensionBridge(Uri endpoint, string channelId, string channelToken,
            Func<object, object> handler, Action<string> log)
            : this(endpoint, channelId, channelToken, handler, log, null)
        {
        }

        public ExtensionBridge(Uri endpoint, string channelId, string channelToken,
            Func<object, object> handler, Action<string> log,
            Func<bool> obsIsConnected, Func<string, string, string> obsSendRaw)
            : this(endpoint, channelId, channelToken, handler, log,
                new ObsLayoutReader(obsIsConnected, obsSendRaw, SystemClock.Instance))
        {
        }

        internal ExtensionBridge(Uri endpoint, string channelId, string channelToken,
            Func<object, object> handler, Action<string> log, ObsLayoutReader obsLayout)
        {
            if (endpoint == null || !endpoint.IsAbsoluteUri
                || !string.Equals(endpoint.Scheme, "wss", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The extension EBS endpoint must be an absolute wss URL.", "endpoint");
            if (string.IsNullOrWhiteSpace(channelId)) throw new ArgumentException("Channel ID is required.", "channelId");
            if (string.IsNullOrWhiteSpace(channelToken)) throw new ArgumentException("Channel token is required.", "channelToken");
            if (HasHeaderWhitespace(channelId) || HasHeaderWhitespace(channelToken))
                throw new ArgumentException("Extension channel credentials contain invalid header characters.");
            _endpoint = endpoint;
            _channelId = channelId.Trim();
            _channelToken = channelToken.Trim();
            _handler = handler ?? throw new ArgumentNullException("handler");
            _log = log;
            _obsLayout = obsLayout;
        }

        public void Start()
        {
            // .NET Framework hosts may not negotiate modern TLS by default.
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            lock (_sync)
            {
                ThrowIfDisposed();
                if (_worker != null) return;
                _worker = Task.Run(RunAsync);
            }
        }

        private async Task RunAsync()
        {
            int reconnectDelaySeconds = 1;
            while (!_dispose.IsCancellationRequested)
            {
                var socket = new ClientWebSocket();
                try
                {
                    // The same worker samples OBS while offline and online. A cached
                    // snapshot is therefore available immediately after reconnect.
                    await PollObsLayoutAsync(null, null, _dispose.Token).ConfigureAwait(false);
                    socket.Options.SetRequestHeader("X-Channel-Id", _channelId);
                    socket.Options.SetRequestHeader("Authorization", "Bearer " + _channelToken);
                    await socket.ConnectAsync(_endpoint, _dispose.Token).ConfigureAwait(false);
                    lock (_sync)
                    {
                        if (_disposed)
                        {
                            socket.Abort();
                            return;
                        }
                        _socket = socket;
                    }
                    reconnectDelaySeconds = 1;
                    await SendCachedLayoutAsync(socket, _dispose.Token).ConfigureAwait(false);
                    await ReceiveAsync(socket, _dispose.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (_dispose.IsCancellationRequested) return;
                    LogFailure("connection", new OperationCanceledException());
                }
                catch (Exception ex)
                {
                    if (!_dispose.IsCancellationRequested) LogFailure("connection", ex);
                }
                finally
                {
                    lock (_sync)
                    {
                        if (ReferenceEquals(_socket, socket)) _socket = null;
                    }
                    try { socket.Abort(); } catch { }
                    socket.Dispose();
                }

                if (_dispose.IsCancellationRequested) return;
                try
                {
                    await DelayBeforeReconnectAsync(reconnectDelaySeconds).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                reconnectDelaySeconds = Math.Min(30, reconnectDelaySeconds * 2);
            }
        }

        private async Task DelayBeforeReconnectAsync(int reconnectDelaySeconds)
        {
            Task reconnectDelay = Task.Delay(TimeSpan.FromSeconds(reconnectDelaySeconds), _dispose.Token);
            while (!reconnectDelay.IsCompleted)
            {
                await PollObsLayoutAsync(null, null, _dispose.Token).ConfigureAwait(false);
                Task pollDelay = Task.Delay(TimeSpan.FromSeconds(1), _dispose.Token);
                await Task.WhenAny(reconnectDelay, pollDelay).ConfigureAwait(false);
            }
            await reconnectDelay.ConfigureAwait(false);
        }

        private async Task ReceiveAsync(ClientWebSocket socket, CancellationToken cancellationToken)
        {
            byte[] receiveBuffer = new byte[16 * 1024];
            var message = new ExtensionMessageBuffer();
            Task<WebSocketReceiveResult> receive = socket.ReceiveAsync(
                new ArraySegment<byte>(receiveBuffer), cancellationToken);
            Task pollDelay = Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            while (!cancellationToken.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                Task completed = await Task.WhenAny(receive, pollDelay).ConfigureAwait(false);
                if (ReferenceEquals(completed, pollDelay))
                {
                    await pollDelay.ConfigureAwait(false);
                    await PollObsLayoutAsync(socket, null, cancellationToken).ConfigureAwait(false);
                    pollDelay = Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                    continue;
                }

                WebSocketReceiveResult frame = await receive.ConfigureAwait(false);
                if (frame.MessageType == WebSocketMessageType.Close)
                {
                    if (socket.State == WebSocketState.CloseReceived && !cancellationToken.IsCancellationRequested)
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", cancellationToken).ConfigureAwait(false);
                    return;
                }

                byte[] content;
                ExtensionMessageStatus status = message.Add(frame.MessageType,
                    new ArraySegment<byte>(receiveBuffer, 0, frame.Count), frame.EndOfMessage, out content);
                if (status == ExtensionMessageStatus.Text)
                {
                    ExtensionTipCommand command;
                    if (TryParseCommand(content, _channelId, out command) && !cancellationToken.IsCancellationRequested)
                        await HandleAndSendAsync(socket, command, cancellationToken).ConfigureAwait(false);
                }
                if (status != ExtensionMessageStatus.Incomplete) message = new ExtensionMessageBuffer();
                receive = socket.ReceiveAsync(new ArraySegment<byte>(receiveBuffer), cancellationToken);
            }
        }

        private Task HandleAndSendAsync(ClientWebSocket socket, ExtensionTipCommand command,
            CancellationToken cancellationToken)
        {
            return HandleAndSendAsync(command, (bytes, token) => SendSocketAsync(socket, bytes, token),
                cancellationToken);
        }

        private async Task HandleAndSendAsync(ExtensionTipCommand command,
            Func<byte[], CancellationToken, Task> send, CancellationToken cancellationToken)
        {
            ExtensionTipResult result;
            try
            {
                // Dispose takes the same lock before cancellation. Once disposal starts,
                // no new handler can mutate engine state or send a chat response.
                lock (_sync)
                {
                    if (_disposed) return;
                    result = _handler(command) as ExtensionTipResult;
                    if (result == null || !string.Equals(result.RequestId, command.RequestId, StringComparison.Ordinal))
                        throw new InvalidOperationException("The extension handler returned an invalid result.");
                }
            }
            catch (Exception ex)
            {
                result = ExtensionTipResult.Error(command.RequestId);
                if (!_dispose.IsCancellationRequested) LogFailure("request", ex);
            }

            if (_dispose.IsCancellationRequested) return;
            byte[] payload = SerializeResult(result);
            await SendPayloadAsync(payload, send, cancellationToken).ConfigureAwait(false);
        }

        private async Task PollObsLayoutAsync(ClientWebSocket socket,
            Func<byte[], CancellationToken, Task> testSend, CancellationToken cancellationToken)
        {
            Task<bool> update;
            lock (_sync)
            {
                if (_disposed || _obsLayout == null || cancellationToken.IsCancellationRequested) return;
                // CPH raw calls are synchronous and cannot be cancelled. Keep one
                // abandoned call at most; never start an overlapping OBS request.
                if (_obsUpdate == null) _obsUpdate = _obsLayout.TryUpdateAsync();
                update = _obsUpdate;
            }

            Task timeout = Task.Delay(TimeSpan.FromMilliseconds(ObsUpdateTimeoutMilliseconds), cancellationToken);
            Task completed = await Task.WhenAny(update, timeout).ConfigureAwait(false);
            if (!ReferenceEquals(completed, update)) return;

            lock (_sync)
            {
                if (!ReferenceEquals(_obsUpdate, update)) return;
                _obsUpdate = null;
            }
            bool changed;
            try { changed = await update.ConfigureAwait(false); }
            catch { return; } // TryUpdate already isolates OBS failures and raw content.
            if (!changed || (socket == null && testSend == null)) return;
            if (testSend != null)
                await SendCachedLayoutAsync(testSend, cancellationToken).ConfigureAwait(false);
            else
                await SendCachedLayoutAsync(socket, cancellationToken).ConfigureAwait(false);
        }

        private Task SendCachedLayoutAsync(ClientWebSocket socket, CancellationToken cancellationToken)
        {
            return SendCachedLayoutAsync((bytes, token) => SendSocketAsync(socket, bytes, token), cancellationToken);
        }

        private async Task SendCachedLayoutAsync(Func<byte[], CancellationToken, Task> send,
            CancellationToken cancellationToken)
        {
            if (_obsLayout == null || IsDisposed()) return;
            ExtensionLayout layout = _obsLayout.Current;
            if (layout == null) return;
            byte[] payload = SerializeLayout(layout);
            await SendPayloadAsync(payload, send, cancellationToken).ConfigureAwait(false);
        }

        private async Task SendPayloadAsync(byte[] payload, Func<byte[], CancellationToken, Task> send,
            CancellationToken cancellationToken)
        {
            if (payload.Length > MaxMessageBytes) throw new InvalidOperationException("Extension payload exceeds the frame limit.");
            await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (IsDisposed() || _dispose.IsCancellationRequested) return;
                await send(payload, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        private static Task SendSocketAsync(ClientWebSocket socket, byte[] payload, CancellationToken cancellationToken)
        {
            return socket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text,
                true, cancellationToken);
        }

        private bool IsDisposed()
        {
            lock (_sync) return _disposed;
        }

        internal Task HandleCommandForTests(ExtensionTipCommand command,
            Func<byte[], CancellationToken, Task> send,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            return HandleAndSendAsync(command, send, cancellationToken);
        }

        internal Task PollObsLayoutForTests(Func<byte[], CancellationToken, Task> send,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            return PollObsLayoutAsync(null, send, cancellationToken);
        }

        internal Task SendCachedLayoutForTests(Func<byte[], CancellationToken, Task> send,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            return SendCachedLayoutAsync(send, cancellationToken);
        }

        internal static bool TryParseCommand(byte[] content, string expectedChannelId, out ExtensionTipCommand command)
        {
            command = null;
            if (content == null || content.Length == 0 || content.Length > MaxMessageBytes) return false;
            try
            {
                string json = StrictUtf8.GetString(content);
                using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json), false))
                {
                    var serializer = new DataContractJsonSerializer(typeof(ExtensionTipCommand));
                    command = serializer.ReadObject(stream) as ExtensionTipCommand;
                }
            }
            catch
            {
                return false;
            }

            if (command == null || !string.Equals(command.Type, "consume_tip", StringComparison.Ordinal)
                || !string.Equals(command.ChannelId, expectedChannelId, StringComparison.Ordinal)
                || !IsRequestId(command.RequestId) || !IsNumericId(command.ViewerId))
            {
                command = null;
                return false;
            }
            return true;
        }

        internal static byte[] SerializeResult(ExtensionTipResult result)
        {
            if (result == null) throw new ArgumentNullException("result");
            return SerializeDto(result);
        }

        internal static byte[] SerializeLayout(ExtensionLayout layout)
        {
            if (layout == null) throw new ArgumentNullException("layout");
            return SerializeDto(layout);
        }

        private static byte[] SerializeDto<T>(T value)
        {
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
                return stream.ToArray();
            }
        }

        private static bool IsRequestId(string value)
        {
            if (value == null || value.Length < 16 || value.Length > 64) return false;
            foreach (char c in value)
            {
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9') || c == '_' || c == '-')) return false;
            }
            return true;
        }

        private static bool IsNumericId(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            foreach (char c in value) if (c < '0' || c > '9') return false;
            return true;
        }

        private static bool HasHeaderWhitespace(string value)
        {
            return value.IndexOfAny(new char[] { '\r', '\n', '\0' }) >= 0;
        }

        private void LogFailure(string operation, Exception ex)
        {
            if (_log == null || _dispose.IsCancellationRequested) return;
            try { _log("TipBot extension " + operation + " failed (" + ex.GetType().Name + ")."); }
            catch { }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException("ExtensionBridge");
        }

        public void Dispose()
        {
            Task worker;
            ClientWebSocket socket;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                worker = _worker;
                socket = _socket;
                _socket = null;
            }

            _dispose.Cancel();
            if (socket != null)
            {
                try { socket.Abort(); } catch { }
            }
            if (worker != null)
            {
                try { worker.GetAwaiter().GetResult(); }
                catch { }
            }
            _sendLock.Dispose();
            _dispose.Dispose();
        }
    }
}
