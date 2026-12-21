using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Veyra.Core.Http;

namespace Veyra.Core.Realtime;

/// <summary>Waits the events connection uses; tests shorten them.</summary>
public sealed record RealtimeTiming
{
    public static RealtimeTiming Default { get; } = new();

    /// <summary>First reconnect wait after a failure; doubles per failure.</summary>
    public TimeSpan InitialBackoff { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Longest server Retry-After honoured.</summary>
    public TimeSpan MaxRetryAfter { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Wait after <c>4002 credential_invalid</c> once the session has been refreshed.</summary>
    public TimeSpan AfterCredentialInvalid { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Wait after <c>4004 authority_unavailable</c>.</summary>
    public TimeSpan AfterAuthorityUnavailable { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// Keeps Silo's events socket (<c>/api/v2/events/ws</c>, protocol <c>silo.events.v2</c>) connected for the signed-in
/// profile: mints a single-use ticket per connection, declares its channels on the URL, and follows the reconnect rules
/// of Silo's own web client (docs/realtime-api.md). Events fire on a background thread.
/// </summary>
public sealed class EventsConnection : IAsyncDisposable
{
    public const string Protocol = "silo.events.v2";

    private readonly SiloClient _client;
    private readonly IReadOnlyList<string> _channels;
    private readonly IEventsTransport _transport;
    private readonly RealtimeTiming _timing;
    private readonly CancellationTokenSource _life = new();
    private Task? _loop;
    private volatile bool _isLive;

    public EventsConnection(SiloClient client, IReadOnlyList<string> channels, IEventsTransport? transport = null, RealtimeTiming? timing = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        ArgumentNullException.ThrowIfNull(channels);
        if (channels.Count == 0)
        {
            throw new ArgumentException("At least one channel is needed.", nameof(channels));
        }

        _channels = channels;
        _transport = transport ?? new WebSocketEventsTransport();
        _timing = timing ?? RealtimeTiming.Default;
    }

    /// <summary>True while subscribed: events are arriving as they happen.</summary>
    public bool IsLive => _isLive;

    /// <summary>The server can't or won't serve this client events; the connection has stopped for good.</summary>
    public bool IsUnavailable { get; private set; }

    /// <summary>An event frame on one of the subscribed channels.</summary>
    public event EventHandler<RealtimeEvent>? EventReceived;

    /// <summary>Subscribed (true) or disconnected (false).</summary>
    public event EventHandler<bool>? LiveChanged;

    /// <summary>
    /// Events may have been missed (the connection came back after a drop) or the viewer's access changed: anything
    /// shown from the server should be read again. Delivery is best effort, so this is the catch-up signal.
    /// </summary>
    public event EventHandler? ResyncNeeded;

    /// <summary>The connection gave up for good (old server, not allowed, signed out). The message says why.</summary>
    public event EventHandler<string>? Unavailable;

    public void Start() => _loop ??= Task.Run(RunAsync);

    public async ValueTask DisposeAsync()
    {
        await _life.CancelAsync().ConfigureAwait(false);
        if (_loop is { } loop)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // stopping
            }
        }

        _life.Dispose();
    }

    /// <summary>The events socket URL with the declared channels (ws:// for http servers).</summary>
    public Uri SocketUri()
    {
        var b = new UriBuilder(_client.BuildUri("/api/v2/events/ws"))
        {
            Query = "channels=" + string.Join(',', _channels.Select(Uri.EscapeDataString)),
        };
        b.Scheme = b.Scheme == Uri.UriSchemeHttps ? "wss" : "ws";
        return b.Uri;
    }

    /// <summary>Silo's web backoff: 1 s doubling to 30 s, up to half taken off at random, never sooner than Retry-After.</summary>
    public static TimeSpan Backoff(int failures, TimeSpan? retryAfter, RealtimeTiming timing, double random)
    {
        ArgumentNullException.ThrowIfNull(timing);
        double full = Math.Min(timing.MaxBackoff.TotalMilliseconds, timing.InitialBackoff.TotalMilliseconds * Math.Pow(2, Math.Clamp(failures - 1, 0, 16)));
        var wait = TimeSpan.FromMilliseconds(full - (full / 2 * Math.Clamp(random, 0, 1)));
        if (retryAfter is { } ra)
        {
            TimeSpan floor = ra < timing.MaxRetryAfter ? ra : timing.MaxRetryAfter;
            if (floor > wait)
            {
                wait = floor;
            }
        }

        return wait;
    }

    private async Task RunAsync()
    {
        CancellationToken stop = _life.Token;
        int failures = 0;
        bool connectedBefore = false;
        bool resync = false;
        while (!stop.IsCancellationRequested)
        {
            TimeSpan wait;
            string? sentToken = _client.Tokens?.AccessToken;
            EventsSocketTicket ticket;
            try
            {
                ticket = await _client.SendAsync<EventsSocketTicket>(HttpMethod.Post, "/api/v2/events/ws-ticket", null, AuthMode.Profile,
                    singleAttempt: false, stop).ConfigureAwait(false);
            }
            catch (SiloApiException ex) when (IsPermanent(ex))
            {
                GiveUp(ex.Status == HttpStatusCode.NotFound ? "This server doesn't offer live updates." : ex.UserMessage);
                return;
            }
            catch (Exception ex) when (!stop.IsCancellationRequested && ex is SiloApiException or HttpRequestException or TaskCanceledException or JsonException)
            {
                resync = connectedBefore;
                await DelayAsync(Backoff(++failures, (ex as SiloApiException)?.RetryAfter, _timing, Random.Shared.NextDouble()), stop).ConfigureAwait(false);
                continue;
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (ticket.Protocol != Protocol)
            {
                GiveUp($"This server's live updates use a protocol Veyra doesn't know ({ticket.Protocol}).");
                return;
            }

            Outcome outcome;
            try
            {
                await using IEventsSocket socket = await _transport.ConnectAsync(SocketUri(), [Protocol, "silo.ticket." + ticket.Ticket],
                    _client.Identity.UserAgent, stop).ConfigureAwait(false);
                if (socket.SubProtocol != Protocol)
                {
                    GiveUp("The server answered with an unexpected live-update protocol.");
                    return;
                }

                outcome = await ReceiveAsync(socket, resync, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or HttpRequestException or OperationCanceledException)
            {
                outcome = new Outcome(false, null, false, false);
            }
            finally
            {
                SetLive(false);
            }

            if (outcome.NoChannels)
            {
                GiveUp("The server allowed none of the live-update channels.");
                return;
            }

            if (outcome.Subscribed)
            {
                connectedBefore = true;
                resync = false;
            }

            if (outcome.Hello)
            {
                failures = 0;
            }

            switch (outcome.CloseStatus)
            {
                case RealtimeCloseCodes.AccessChanged:
                    resync = true;
                    wait = TimeSpan.Zero;
                    break;
                case RealtimeCloseCodes.LifetimeEnded:
                    // Routine rotation (five-minute lifetime or token expiry): reconnect at once.
                    wait = TimeSpan.Zero;
                    break;
                case RealtimeCloseCodes.CredentialInvalid:
                    bool refreshed;
                    try
                    {
                        refreshed = await _client.RefreshAsync(sentToken, stop).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !stop.IsCancellationRequested)
                    {
                        refreshed = true; // couldn't tell; try again later
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    if (!refreshed)
                    {
                        GiveUp("The session has ended.");
                        return;
                    }

                    resync = connectedBefore;
                    wait = _timing.AfterCredentialInvalid;
                    break;
                case RealtimeCloseCodes.AuthorityUnavailable:
                    resync = connectedBefore;
                    wait = _timing.AfterAuthorityUnavailable;
                    break;
                default:
                    resync = connectedBefore;
                    wait = Backoff(++failures, null, _timing, Random.Shared.NextDouble());
                    break;
            }

            await DelayAsync(wait, stop).ConfigureAwait(false);
        }
    }

    private async Task<Outcome> ReceiveAsync(IEventsSocket socket, bool resync, CancellationToken stop)
    {
        bool hello = false;
        bool subscribed = false;
        while (true)
        {
            EventsFrame frame = await socket.ReceiveAsync(stop).ConfigureAwait(false);
            if (frame.Closed)
            {
                return new Outcome(hello, frame.CloseStatus, subscribed, false);
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(frame.Text!);
            }
            catch (JsonException)
            {
                continue;
            }

            using (doc)
            {
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out JsonElement typeEl) || typeEl.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                switch (typeEl.GetString())
                {
                    case "hello":
                        hello = true;
                        break;
                    case "subscribed":
                        if (!root.TryGetProperty("channels", out JsonElement accepted) || accepted.ValueKind != JsonValueKind.Array || accepted.GetArrayLength() == 0)
                        {
                            return new Outcome(hello, null, false, true);
                        }

                        subscribed = true;
                        SetLive(true);
                        if (resync)
                        {
                            resync = false;
                            ResyncNeeded?.Invoke(this, EventArgs.Empty);
                        }

                        break;
                    case "event":
                        if (Str(root, "channel") is { } channel && Str(root, "event") is { } name)
                        {
                            JsonElement data = root.TryGetProperty("data", out JsonElement d) ? d.Clone() : default;
                            EventReceived?.Invoke(this, new RealtimeEvent(channel, name, data));
                        }

                        break;
                    case "access_changed":
                        // The 4001 close follows; the catch-up happens on the next subscription.
                        break;
                }
            }
        }
    }

    private static string? Str(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Answers that retrying won't change: no events route, not allowed, PIN proof or session gone.</summary>
    private static bool IsPermanent(SiloApiException ex) =>
        (int)ex.Status is 400 or 401 or 403 or 404 or 406 or 422;

    private void SetLive(bool live)
    {
        if (_isLive != live)
        {
            _isLive = live;
            LiveChanged?.Invoke(this, live);
        }
    }

    private void GiveUp(string reason)
    {
        IsUnavailable = true;
        SetLive(false);
        Unavailable?.Invoke(this, reason);
    }

    private static async Task DelayAsync(TimeSpan wait, CancellationToken stop)
    {
        if (wait <= TimeSpan.Zero)
        {
            return;
        }

        try
        {
            await Task.Delay(wait, stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // stopping; the loop checks the token
        }
    }

    private readonly record struct Outcome(bool Hello, int? CloseStatus, bool Subscribed, bool NoChannels);
}
