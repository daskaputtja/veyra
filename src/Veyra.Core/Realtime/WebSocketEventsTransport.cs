using System.Net.WebSockets;
using System.Text;

namespace Veyra.Core.Realtime;

/// <summary>The real transport: <see cref="ClientWebSocket"/>, which answers the server's pings itself.</summary>
public sealed class WebSocketEventsTransport : IEventsTransport
{
    /// <summary>Largest frame accepted; event frames carry ids and state, never lists.</summary>
    private const int MaxFrameBytes = 1024 * 1024;

    public async Task<IEventsSocket> ConnectAsync(Uri uri, IReadOnlyList<string> subProtocols, string userAgent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subProtocols);
        var socket = new ClientWebSocket();
        try
        {
            foreach (string protocol in subProtocols)
            {
                socket.Options.AddSubProtocol(protocol);
            }

            socket.Options.SetRequestHeader("User-Agent", userAgent);
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            await socket.ConnectAsync(uri, cancellationToken).ConfigureAwait(false);
            return new Socket(socket);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private sealed class Socket(ClientWebSocket socket) : IEventsSocket
    {
        private readonly byte[] _buffer = new byte[16 * 1024];
        private readonly MemoryStream _message = new();

        public string? SubProtocol => socket.SubProtocol;

        public async Task<EventsFrame> ReceiveAsync(CancellationToken cancellationToken)
        {
            _message.SetLength(0);
            while (true)
            {
                WebSocketReceiveResult result = await socket.ReceiveAsync(_buffer, cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    int? status = result.CloseStatus is { } s ? (int)s : null;
                    await TryAnswerCloseAsync().ConfigureAwait(false);
                    return EventsFrame.Close(status);
                }

                _message.Write(_buffer, 0, result.Count);
                if (_message.Length > MaxFrameBytes)
                {
                    throw new WebSocketException(WebSocketError.Faulted, "The server sent an oversized events frame.");
                }

                if (!result.EndOfMessage)
                {
                    continue;
                }

                if (result.MessageType == WebSocketMessageType.Text)
                {
                    return EventsFrame.Message(Encoding.UTF8.GetString(_message.GetBuffer(), 0, (int)_message.Length));
                }

                _message.SetLength(0); // binary frames are not part of the protocol
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (socket.State == WebSocketState.Open)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                try
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException)
                {
                    // The connection is going away either way.
                }
            }

            socket.Dispose();
            await _message.DisposeAsync().ConfigureAwait(false);
        }

        private async Task TryAnswerCloseAsync()
        {
            if (socket.State != WebSocketState.CloseReceived)
            {
                return;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException)
            {
                // The server drops the connection a second after its close frame anyway.
            }
        }
    }
}
