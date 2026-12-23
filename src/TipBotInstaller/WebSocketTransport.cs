using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TipBotInstaller
{
    internal sealed class WebSocketTransport : IDisposable
    {
        private readonly ClientWebSocket _socket = new ClientWebSocket();
        private readonly int _maximumBytes;
        private readonly SemaphoreSlim _sync = new SemaphoreSlim(1, 1);

        internal WebSocketTransport(int maximumBytes = 1024 * 1024)
        {
            _maximumBytes = maximumBytes;
        }

        internal async Task ConnectAsync(Uri uri, CancellationToken cancellation)
        {
            using (var timeout = Timeout(cancellation))
                await _socket.ConnectAsync(uri, timeout.Token).ConfigureAwait(false);
        }

        internal async Task SendAsync(string text, CancellationToken cancellation)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            if (bytes.Length > _maximumBytes) throw new InstallerException("WebSocket request is too large.");
            await _sync.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                using (var timeout = Timeout(cancellation))
                    await _socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, timeout.Token).ConfigureAwait(false);
            }
            finally { _sync.Release(); }
        }

        internal async Task<string> ReceiveAsync(CancellationToken cancellation)
        {
            using (var output = new MemoryStream())
            {
                while (true)
                {
                    byte[] buffer = new byte[8192];
                    WebSocketReceiveResult result;
                    using (var timeout = Timeout(cancellation))
                        result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), timeout.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) throw new InstallerException("WebSocket connection was closed.");
                    if (result.MessageType != WebSocketMessageType.Text || output.Length > _maximumBytes - result.Count)
                        throw new InstallerException("WebSocket response is invalid or too large.");
                    output.Write(buffer, 0, result.Count);
                    if (result.EndOfMessage) return Encoding.UTF8.GetString(output.ToArray());
                }
            }
        }

        private static CancellationTokenSource Timeout(CancellationToken cancellation)
        {
            var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(15000);
            return timeout;
        }

        public void Dispose()
        {
            try { if (_socket.State == WebSocketState.Open) _socket.Abort(); } catch { }
            _socket.Dispose();
            _sync.Dispose();
        }
    }
}
