using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OpenAIRealtime.Transport
{
    /// <summary>
    /// <see cref="IRealtimeTransport"/> implementation backed by
    /// <see cref="ClientWebSocket"/>. Works in the Unity Editor and on desktop
    /// (Mono/IL2CPP) standalone players, which support custom request headers.
    ///
    /// NOTE: <c>ClientWebSocket</c> custom headers are NOT supported on WebGL.
    /// For a WebGL build, implement <see cref="IRealtimeTransport"/> with a JS
    /// WebSocket bridge (and pass auth via an ephemeral token in a sub-protocol).
    ///
    /// Sends are serialized through a single background loop so the underlying
    /// socket is never written to concurrently (a hard requirement of ClientWebSocket).
    /// </summary>
    public sealed class WebSocketRealtimeTransport : IRealtimeTransport
    {
        private const int ReceiveBufferSize = 8192;

        private ClientWebSocket _socket;
        private CancellationTokenSource _cts;
        private Task _receiveLoop;
        private Task _sendLoop;

        private readonly ConcurrentQueue<string> _outgoing = new ConcurrentQueue<string>();
        private readonly SemaphoreSlim _outgoingSignal = new SemaphoreSlim(0);

        private readonly bool _overrideProxy;
        private readonly IWebProxy _proxy;
        private readonly int _connectTimeoutSeconds;

        /// <param name="overrideProxy">If true, explicitly set the socket's proxy (bypassing the OS default).</param>
        /// <param name="proxy">The proxy to use when overriding; null means a direct connection.</param>
        /// <param name="connectTimeoutSeconds">Abort the connect attempt after this many seconds (0 = no timeout).</param>
        public WebSocketRealtimeTransport(IWebProxy proxy = null, bool overrideProxy = false, int connectTimeoutSeconds = 15)
        {
            _proxy = proxy;
            _overrideProxy = overrideProxy;
            _connectTimeoutSeconds = connectTimeoutSeconds;
        }

        public bool IsConnected => _socket != null && _socket.State == WebSocketState.Open;

        public event Action OnOpen;
        public event Action<string> OnMessage;
        public event Action<string> OnError;
        public event Action<string> OnClose;

        public async Task ConnectAsync(Uri uri, IDictionary<string, string> headers, CancellationToken cancellationToken)
        {
            _socket = new ClientWebSocket();
            if (headers != null)
            {
                foreach (var kvp in headers)
                    _socket.Options.SetRequestHeader(kvp.Key, kvp.Value);
            }

            // Proxy: by default ClientWebSocket uses the OS proxy, which can silently
            // hang if it points at a dead proxy. Allow forcing direct (null) or a custom one.
            if (_overrideProxy)
                _socket.Options.Proxy = _proxy;

            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            // Bound the connect so a blocked endpoint fails fast instead of hanging forever.
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
            {
                if (_connectTimeoutSeconds > 0)
                    connectCts.CancelAfter(TimeSpan.FromSeconds(_connectTimeoutSeconds));

                try
                {
                    await _socket.ConnectAsync(uri, connectCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"WebSocket connect timed out after {_connectTimeoutSeconds}s. The endpoint is " +
                        "likely blocked or the proxy is wrong — check RealtimeConfig.proxyMode.");
                }
            }

            OnOpen?.Invoke();

            _receiveLoop = Task.Run(() => ReceiveLoopAsync(_cts.Token));
            _sendLoop = Task.Run(() => SendLoopAsync(_cts.Token));
        }

        public Task SendAsync(string text)
        {
            _outgoing.Enqueue(text);
            _outgoingSignal.Release();
            return Task.CompletedTask;
        }

        private async Task SendLoopAsync(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await _outgoingSignal.WaitAsync(token).ConfigureAwait(false);
                    while (_outgoing.TryDequeue(out var text))
                    {
                        if (_socket.State != WebSocketState.Open)
                            return;

                        var bytes = Encoding.UTF8.GetBytes(text);
                        await _socket.SendAsync(
                            new ArraySegment<byte>(bytes),
                            WebSocketMessageType.Text,
                            endOfMessage: true,
                            cancellationToken: token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) { /* normal shutdown */ }
            catch (Exception ex)
            {
                OnError?.Invoke($"Send loop error: {ex.Message}");
            }
        }

        private async Task ReceiveLoopAsync(CancellationToken token)
        {
            var buffer = new byte[ReceiveBufferSize];
            var messageBuilder = new StringBuilder();

            try
            {
                while (!token.IsCancellationRequested && _socket.State == WebSocketState.Open)
                {
                    WebSocketReceiveResult result;
                    messageBuilder.Clear();

                    do
                    {
                        result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);

                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            await CloseInternalAsync(WebSocketCloseStatus.NormalClosure, "Server closed").ConfigureAwait(false);
                            OnClose?.Invoke(result.CloseStatusDescription ?? "Server closed");
                            return;
                        }

                        messageBuilder.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                    }
                    while (!result.EndOfMessage);

                    if (messageBuilder.Length > 0)
                        OnMessage?.Invoke(messageBuilder.ToString());
                }
            }
            catch (OperationCanceledException) { /* normal shutdown */ }
            catch (Exception ex)
            {
                OnError?.Invoke($"Receive loop error: {ex.Message}");
                OnClose?.Invoke(ex.Message);
            }
        }

        public async Task CloseAsync()
        {
            await CloseInternalAsync(WebSocketCloseStatus.NormalClosure, "Client closed").ConfigureAwait(false);
            OnClose?.Invoke("Client closed");
        }

        private async Task CloseInternalAsync(WebSocketCloseStatus status, string reason)
        {
            try { _cts?.Cancel(); } catch { /* ignore */ }

            if (_socket != null && (_socket.State == WebSocketState.Open || _socket.State == WebSocketState.CloseReceived))
            {
                try
                {
                    await _socket.CloseAsync(status, reason, CancellationToken.None).ConfigureAwait(false);
                }
                catch { /* socket may already be torn down */ }
            }
        }

        public void Dispose()
        {
            try { _cts?.Cancel(); } catch { /* ignore */ }
            _socket?.Dispose();
            _cts?.Dispose();
            _outgoingSignal?.Dispose();
        }
    }
}
