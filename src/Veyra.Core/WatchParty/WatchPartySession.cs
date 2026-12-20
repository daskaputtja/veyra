using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Veyra.Core.Http;

namespace Veyra.Core.WatchParty;

/// <summary>Why this device's part in a party ended.</summary>
public enum PartyEndReason
{
    /// <summary>We left (closed the socket on purpose).</summary>
    Left,

    /// <summary>The host ended the party, or the host's grace ran out.</summary>
    Closed,

    /// <summary>This profile joined the party on another device.</summary>
    Replaced,

    /// <summary>The connection could not be restored.</summary>
    ConnectionLost,

    /// <summary>The server refused us (room gone, not allowed).</summary>
    Refused,
}

/// <summary>
/// One engagement in a Watch Party room: holds the room snapshot and proof, keeps the room socket
/// connected (ticket, subprotocols, clock pings, Silo's reconnect rules) and exposes the room actions.
/// Events fire on background threads.
/// </summary>
public sealed class WatchPartySession : IAsyncDisposable
{
    private static readonly TimeSpan StableConnection = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(150);
    private static readonly int[] BackoffMs = [500, 1000, 2000, 5000];
    private const int GiveUpFailures = 6;

    private readonly WatchPartyApi _api;
    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _life = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly object _stateLock = new();
    private ClientWebSocket? _socket;
    private Task? _loop;
    private string _proof;
    private RoomSnapshot _room;
    private int _epoch;
    private bool _ended;

    private WatchPartySession(WatchPartyApi api, RoomRead read, TimeProvider? time)
    {
        _api = api;
        _time = time ?? TimeProvider.System;
        _proof = read.RoomAccessToken;
        _room = read.Room;
        Clock = new RoomClock(_time);
    }

    public RoomSnapshot Room
    {
        get
        {
            lock (_stateLock)
            {
                return _room;
            }
        }
    }

    public string RoomId => Room.RoomId;

    public RoomClock Clock { get; }

    public bool IsConnected => _socket?.State == WebSocketState.Open;

    /// <summary>Changes each time the socket reconnects; attachments belong to one epoch.</summary>
    public int Epoch => Volatile.Read(ref _epoch);

    /// <summary>Web link to share (server base + invite path), host only.</summary>
    public Uri? InviteLink => Room.InvitePath is { Length: > 0 } path ? new Uri(_api.Client.BaseUri.AbsoluteUri.TrimEnd('/') + path) : null;

    public event EventHandler<RoomSnapshot>? SnapshotChanged;

    public event EventHandler<TransportCommand>? CommandReceived;

    public event EventHandler<RoomActivity>? Activity;

    public event EventHandler<bool>? ConnectionChanged;

    public event EventHandler<PartyEndReason>? Ended;

    /// <summary>Action-level errors the server reports on the socket (shown, not fatal).</summary>
    public event EventHandler<string>? ServerError;

    public static async Task<WatchPartySession> CreateAsync(WatchPartyApi api, TimeProvider? time = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(api);
        var session = new WatchPartySession(api, await api.CreateAsync(cancellationToken: cancellationToken).ConfigureAwait(false), time);
        session.Start();
        return session;
    }

    /// <summary>Joins with a code ("ABCD 2345") or a pasted invite link.</summary>
    public static async Task<WatchPartySession> JoinAsync(WatchPartyApi api, string codeOrLink, TimeProvider? time = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(api);
        string? token = WatchPartyApi.JoinTokenFromLink(codeOrLink);
        string? code = token is null ? WatchPartyApi.NormalizeCode(codeOrLink) : null;
        if (token is null && code is null)
        {
            throw new SiloApiException("invalid_code", "That isn't a Watch Party code. Codes are 8 letters and numbers, like K7MP Q2RS.");
        }

        var session = new WatchPartySession(api, await api.JoinAsync(code, token, cancellationToken).ConfigureAwait(false), time);
        session.Start();
        return session;
    }

    // ---- room actions -------------------------------------------------------------------------

    public Task StageAsync(string contentId, string? fileId, string? libraryId) =>
        Apply(_api.StageAsync(RoomId, contentId, fileId, libraryId, _life.Token));

    public Task StartPlaybackAsync() => Apply(_api.StartAsync(RoomId, _life.Token));

    /// <summary>Selects and starts in one step.</summary>
    public Task PlayNowAsync(string contentId, string? fileId, string? libraryId) =>
        Apply(_api.SelectAsync(RoomId, contentId, fileId, libraryId, _life.Token));

    public Task ReturnToLobbyAsync() => Apply(_api.StopAsync(RoomId, _life.Token));

    public Task SetEveryoneCanControlAsync(bool everyone) => Apply(_api.SetPolicyAsync(RoomId, everyone, _life.Token));

    public Task ReportSourceFailureAsync(string failedFileId, string reason) =>
        Apply(_api.SourceFallbackAsync(RoomId, _proof, Room.SelectionRevision, failedFileId, reason, _life.Token));

    /// <summary>Ends the party for everyone (host).</summary>
    public async Task EndAsync()
    {
        await _api.EndAsync(RoomId, _life.Token).ConfigureAwait(false);
        await FinishAsync(PartyEndReason.Closed).ConfigureAwait(false);
    }

    /// <summary>Leaves: there is no leave call; closing the socket is leaving.</summary>
    public Task LeaveAsync() => FinishAsync(PartyEndReason.Left);

    public Task SetLobbyReadyAsync(bool ready) => SendAsync(new { type = "lobby_ready", ready });

    /// <summary>Asks the room to play, pause or seek; our player changes only when the command arrives.</summary>
    public Task RequestTransportAsync(string action, double positionSeconds, bool isPaused, string? intent = null) =>
        SendAsync(new { type = "transport_request", action, position_seconds = Math.Max(0, positionSeconds), is_paused = isPaused, intent });

    public Task AttachAsync(string sessionId) => SendAsync(new { type = "attach_session", session_id = sessionId });

    public Task ReportStateAsync(string sessionId, double position, bool paused, string? commandId, bool? isReady) =>
        SendAsync(new { type = "state_report", session_id = sessionId, position_seconds = Math.Max(0, position), is_paused = paused, command_id = commandId, is_ready = isReady });

    public Task ReportReadyAsync(string sessionId, double position, bool paused, string? commandId) =>
        SendAsync(new { type = "ready", session_id = sessionId, position_seconds = Math.Max(0, position), is_paused = paused, command_id = commandId });

    public Task ReportBufferingAsync(string sessionId, double position) =>
        SendAsync(new { type = "buffering", session_id = sessionId, position_seconds = Math.Max(0, position), is_paused = false });

    public async ValueTask DisposeAsync()
    {
        await FinishAsync(PartyEndReason.Left).ConfigureAwait(false);
        _life.Dispose();
        _sendLock.Dispose();
    }

    // ---- socket -------------------------------------------------------------------------------

    private void Start() => _loop = Task.Run(SocketLoopAsync);

    private async Task SocketLoopAsync()
    {
        int failures = 0;
        DateTimeOffset lastHealthy = _time.GetUtcNow();
        bool proofRenewedForThisFailure = false;
        _ = RenewProofLoopAsync();
        while (!_life.IsCancellationRequested && !_ended)
        {
            RoomSocketTicket ticket;
            try
            {
                ticket = await _api.MintTicketAsync(RoomId, _proof, _life.Token).ConfigureAwait(false);
            }
            catch (SiloApiException ex) when (ex.Status == HttpStatusCode.Forbidden && !proofRenewedForThisFailure)
            {
                proofRenewedForThisFailure = true;
                await TryRenewProofAsync().ConfigureAwait(false);
                continue;
            }
            catch (SiloApiException ex) when ((int)ex.Status is 403 or 404 or 409 or 422)
            {
                await FinishAsync(ex.Status == HttpStatusCode.Conflict ? PartyEndReason.Closed : PartyEndReason.Refused).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is SiloApiException or HttpRequestException or TaskCanceledException && !_life.IsCancellationRequested)
            {
                if (!await BackoffAsync(++failures, lastHealthy).ConfigureAwait(false))
                {
                    return;
                }

                continue;
            }

            if (ticket.Protocol != "silo.room.v2" || ticket.ExpiresIn <= 0)
            {
                await Task.Delay(1500, _life.Token).ConfigureAwait(false);
                continue;
            }

            DateTimeOffset opened = _time.GetUtcNow();
            bool gotSnapshot = false;
            var socket = new ClientWebSocket();
            socket.Options.AddSubProtocol("silo.room.v2");
            socket.Options.AddSubProtocol("silo.ticket." + ticket.Ticket);
            socket.Options.SetRequestHeader("User-Agent", _api.Client.Identity.UserAgent);
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            try
            {
                await socket.ConnectAsync(_api.SocketUri(RoomId), _life.Token).ConfigureAwait(false);
                if (socket.SubProtocol != "silo.room.v2")
                {
                    throw new WebSocketException("The server answered with an unexpected room protocol.");
                }

                _socket = socket;
                Interlocked.Increment(ref _epoch);
                Clock.Reset();
                ConnectionChanged?.Invoke(this, true);
                proofRenewedForThisFailure = false;
                // We don't prepare next episodes paused yet, so the server stages them in the lobby instead.
                await SendAsync(new { type = "party_features", preparation = false }).ConfigureAwait(false);
                using var socketLife = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
                _ = PingLoopAsync(socketLife.Token);
                gotSnapshot = await ReceiveLoopAsync(socket, _life.Token).ConfigureAwait(false);
                socketLife.Cancel();
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or HttpRequestException && !_life.IsCancellationRequested)
            {
                // fall through to reconnect
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                _socket = null;
                socket.Dispose();
                ConnectionChanged?.Invoke(this, false);
            }

            if (_ended || _life.IsCancellationRequested)
            {
                return;
            }

            // A socket that lived and delivered a snapshot is a routine rotation (5-minute lifetime): reconnect now.
            if (gotSnapshot && _time.GetUtcNow() - opened >= StableConnection)
            {
                failures = 0;
                lastHealthy = _time.GetUtcNow();
                continue;
            }

            if (gotSnapshot)
            {
                lastHealthy = _time.GetUtcNow();
            }

            if (!await BackoffAsync(++failures, lastHealthy).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    private async Task<bool> BackoffAsync(int failures, DateTimeOffset lastHealthy)
    {
        if (failures >= GiveUpFailures && _time.GetUtcNow() - lastHealthy >= GiveUpAfter)
        {
            await FinishAsync(PartyEndReason.ConnectionLost).ConfigureAwait(false);
            return false;
        }

        int step = BackoffMs[Math.Min(failures - 1, BackoffMs.Length - 1)];
        int jitter = Random.Shared.Next(0, (step / 4) + 1);
        try
        {
            await Task.Delay(step + jitter, _life.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        return true;
    }

    /// <returns>Whether a snapshot arrived on this socket.</returns>
    private async Task<bool> ReceiveLoopAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        bool gotSnapshot = false;
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return gotSnapshot;
            }

            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
            {
                continue;
            }

            DateTimeOffset received = _time.GetUtcNow();
            byte[] frame = message.ToArray();
            message.SetLength(0);
            if (result.MessageType == WebSocketMessageType.Text)
            {
                gotSnapshot |= await HandleFrameAsync(frame, received).ConfigureAwait(false);
                if (_ended)
                {
                    return gotSnapshot;
                }
            }
        }

        return gotSnapshot;
    }

    /// <returns>True for a snapshot frame.</returns>
    private async Task<bool> HandleFrameAsync(byte[] frame, DateTimeOffset received)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(frame);
        }
        catch (JsonException)
        {
            return false;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("type", out JsonElement typeEl))
            {
                return false;
            }

            JsonElement root = doc.RootElement;
            try
            {
                switch (typeEl.GetString())
                {
                    case "snapshot":
                        ApplySnapshot(root.GetProperty("room").Deserialize<RoomSnapshot>(SiloJson.Options)!, fromSocket: true);
                        return true;
                    case "transport_command":
                        CommandReceived?.Invoke(this, root.GetProperty("command").Deserialize<TransportCommand>(SiloJson.Options)!);
                        break;
                    case "pong":
                        Clock.AddSample(Time(root, "client_sent_at"), Time(root, "server_received_at"), Time(root, "server_sent_at"), received);
                        break;
                    case "room_activity":
                        Activity?.Invoke(this, root.Deserialize<RoomActivity>(SiloJson.Options)!);
                        break;
                    case "room_closed":
                        await FinishAsync(PartyEndReason.Closed).ConfigureAwait(false);
                        break;
                    case "connection_replaced":
                        await FinishAsync(PartyEndReason.Replaced).ConfigureAwait(false);
                        break;
                    case "error":
                        string message = root.TryGetProperty("message", out JsonElement m) ? m.GetString() ?? "Error" : "Error";
                        ServerError?.Invoke(this, message);
                        break;
                }
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                // A known frame we couldn't read: re-read the room rather than end the party.
                _ = TryRenewProofAsync();
            }
        }

        return false;
    }

    private static DateTimeOffset Time(JsonElement root, string name) =>
        DateTimeOffset.Parse(root.GetProperty(name).GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    /// <summary>Pings every 2 s until the clock has four samples, then every 15 s.</summary>
    private async Task PingLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await SendAsync(new { type = "ping", client_sent_at = _time.GetUtcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture) })
                    .ConfigureAwait(false);
                await Task.Delay(Clock.SampleCount < 4 ? 2000 : 15000, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Room proofs last 24 h; re-reading the room renews them. Hourly is plenty.</summary>
    private async Task RenewProofLoopAsync()
    {
        try
        {
            while (!_life.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMinutes(60), _life.Token).ConfigureAwait(false);
                await TryRenewProofAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task TryRenewProofAsync()
    {
        try
        {
            RoomRead read = await _api.ReadAsync(RoomId, _proof, _life.Token).ConfigureAwait(false);
            _proof = read.RoomAccessToken;
            ApplySnapshot(read.Room, fromSocket: false);
        }
        catch (SiloApiException ex) when (ex.Status == HttpStatusCode.Conflict || ex.Status == HttpStatusCode.NotFound)
        {
            await FinishAsync(PartyEndReason.Closed).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SiloApiException or HttpRequestException or OperationCanceledException)
        {
        }
    }

    private async Task Apply(Task<RoomRead> call)
    {
        RoomRead read = await call.ConfigureAwait(false);
        _proof = read.RoomAccessToken;
        ApplySnapshot(read.Room, fromSocket: false);
    }

    private void ApplySnapshot(RoomSnapshot snapshot, bool fromSocket)
    {
        lock (_stateLock)
        {
            // Snapshots only move forward; an HTTP answer may not undo a newer socket snapshot.
            if (snapshot.Generation < _room.Generation || (!fromSocket && snapshot.Generation == _room.Generation && _room.AttachedSessionId is not null))
            {
                return;
            }

            _room = snapshot;
        }

        SnapshotChanged?.Invoke(this, snapshot);
        if (snapshot.IsEnded)
        {
            _ = FinishAsync(PartyEndReason.Closed);
        }
    }

    private async Task SendAsync(object frame)
    {
        ClientWebSocket? socket = _socket;
        if (socket is not { State: WebSocketState.Open })
        {
            return;
        }

        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(frame, frame.GetType(), SiloJson.Options));
        await _sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, _life.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or OperationCanceledException)
        {
            // The receive loop notices and reconnects.
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task FinishAsync(PartyEndReason reason)
    {
        lock (_stateLock)
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
        }

        if (_socket is { State: WebSocketState.Open } socket)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "leaving", timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }

        await _life.CancelAsync().ConfigureAwait(false);
        Ended?.Invoke(this, reason);
    }
}
