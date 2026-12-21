using System.Text.Json;

namespace Veyra.Core.Realtime;

/// <summary>A single-use credential for one events socket connection (<c>POST /api/v2/events/ws-ticket</c>).</summary>
public sealed record EventsSocketTicket(string Ticket, int ExpiresIn, int MaxConnectionSeconds, string Protocol);

/// <summary>One <c>event</c> frame from the events socket. <see cref="Data"/> is detached from the frame.</summary>
public sealed record RealtimeEvent(string Channel, string Name, JsonElement Data)
{
    /// <summary>A string member of <see cref="Data"/>, or null.</summary>
    public string? Text(string name) =>
        Data.ValueKind == JsonValueKind.Object && Data.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    /// <summary>A boolean member of <see cref="Data"/>, or false.</summary>
    public bool Flag(string name) =>
        Data.ValueKind == JsonValueKind.Object && Data.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;
}

/// <summary>What one receive on an events socket produced: a text frame, or the end of the connection.</summary>
public readonly record struct EventsFrame(string? Text, bool Closed, int? CloseStatus)
{
    public static EventsFrame Message(string text) => new(text, false, null);

    public static EventsFrame Close(int? status) => new(null, true, status);
}

/// <summary>An open events socket. Implementations answer the server's close handshake themselves.</summary>
public interface IEventsSocket : IAsyncDisposable
{
    /// <summary>The subprotocol the server selected.</summary>
    string? SubProtocol { get; }

    Task<EventsFrame> ReceiveAsync(CancellationToken cancellationToken);
}

/// <summary>Opens events sockets (a real WebSocket in the app, a script in tests).</summary>
public interface IEventsTransport
{
    Task<IEventsSocket> ConnectAsync(Uri uri, IReadOnlyList<string> subProtocols, string userAgent, CancellationToken cancellationToken);
}

/// <summary>Silo's socket close codes (docs/realtime-api.md, "Close codes").</summary>
public static class RealtimeCloseCodes
{
    public const int AccessChanged = 4001;
    public const int CredentialInvalid = 4002;
    public const int LifetimeEnded = 4003;
    public const int AuthorityUnavailable = 4004;
}
