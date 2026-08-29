using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OpenAIRealtime.Transport
{
    /// <summary>
    /// Abstraction over the bidirectional connection used to talk to the OpenAI
    /// Realtime API. The default implementation is a WebSocket
    /// (<see cref="WebSocketRealtimeTransport"/>), but the rest of the system only
    /// depends on this interface, so you can drop in a WebRTC / proxy / mock
    /// transport without touching the client, audio or vision layers.
    ///
    /// Threading contract: the On* events may be raised on a background thread.
    /// Consumers (e.g. <c>RealtimeClient</c>) are responsible for marshalling them
    /// onto Unity's main thread before touching the engine API.
    /// </summary>
    public interface IRealtimeTransport : IDisposable
    {
        bool IsConnected { get; }

        /// <summary>Raised once the connection handshake has completed.</summary>
        event Action OnOpen;

        /// <summary>Raised for every complete text frame received from the server.</summary>
        event Action<string> OnMessage;

        /// <summary>Raised on a transport-level error (message contains the reason).</summary>
        event Action<string> OnError;

        /// <summary>Raised when the connection closes (message contains the reason).</summary>
        event Action<string> OnClose;

        Task ConnectAsync(Uri uri, IDictionary<string, string> headers, CancellationToken cancellationToken);

        /// <summary>Queues a UTF-8 text frame to be sent. Safe to call from any thread.</summary>
        Task SendAsync(string text);

        Task CloseAsync();
    }
}
