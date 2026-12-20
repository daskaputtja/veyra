using Veyra.Core.Playback;

namespace Veyra.Core.WatchParty;

/// <summary>
/// Keeps one local player in step with a Watch Party room, following Silo's synchronisation rules:
/// play the room's pinned file paused at the room position, attach the playback session, execute
/// scheduled transport commands on the server clock, take part in the readiness barrier, report state
/// every 1.5 s, and correct drift with small speed changes (seeking only for big gaps).
/// Local play/pause/seek become requests to the room; the player only changes when the room says so.
/// </summary>
public sealed class RoomPlaybackBinding : IAsyncDisposable
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ReportEvery = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan ReadyEvery = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan DriftEvery = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan DriftSettle = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan AttachResend = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan BufferingGrace = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxLead = TimeSpan.FromSeconds(5);

    private readonly WatchPartySession _room;
    private readonly PlaybackController _controller;
    private readonly IVideoEngine _engine;
    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _life = new();
    private readonly object _lock = new();
    private readonly HashSet<string> _seenCommands = [];

    private long _revision = -1;
    private TransportCommand? _pending;
    private TransportCommand? _applied;
    private DateTimeOffset _appliedAt;
    private DateTimeOffset _reportHoldUntil;
    private DateTimeOffset _lastReport;
    private DateTimeOffset _lastReady;
    private DateTimeOffset _lastDrift;
    private DateTimeOffset _lastAttachSent;
    private DateTimeOffset? _stalledSince;
    private bool _bufferingSent;
    private bool _nudging;
    private int _attachedEpoch = -1;
    private string? _attachedSession;
    private Task? _loop;
    private bool _restarting;

    public RoomPlaybackBinding(WatchPartySession room, PlaybackController controller, IVideoEngine engine, TimeProvider? time = null)
    {
        _room = room ?? throw new ArgumentNullException(nameof(room));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _time = time ?? TimeProvider.System;
        _room.CommandReceived += OnCommand;
        _room.SnapshotChanged += OnSnapshot;
    }

    /// <summary>The room went back to the lobby or ended: close the player.</summary>
    public event EventHandler? LeftPlayback;

    /// <summary>Last command applied, for diagnostics.</summary>
    public TransportCommand? AppliedCommand => _applied;

    public bool IsAttached => _attachedSession is not null && _attachedSession == _controller.SessionId && _room.Room.AttachedSessionId == _attachedSession;

    public bool CanControl => _room.Room.SelfCanControlTransport && _room.Room.UpNext is null;

    public bool CanSeek => _room.Room.CanSeek && _room.Room.UpNext is null;

    /// <summary>Starts the room's current title in this player (paused) and begins synchronising.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await StartSelectionAsync(_room.Room, cancellationToken).ConfigureAwait(false);
        _loop = Task.Run(LoopAsync, CancellationToken.None);
    }

    /// <summary>Ask the room to play or pause (everyone follows when the command arrives).</summary>
    public Task RequestPlayPauseAsync()
    {
        if (!CanControl)
        {
            return Task.CompletedTask;
        }

        bool roomPaused = _applied is null || !_applied.RoomPlays;
        return _room.RequestTransportAsync(roomPaused ? "play" : "pause", _controller.SourcePosition, isPaused: !roomPaused);
    }

    /// <summary>Ask the room to jump to <paramref name="sourceSeconds"/>.</summary>
    public Task RequestSeekAsync(double sourceSeconds, string? intent = null)
    {
        if (!CanSeek)
        {
            return Task.CompletedTask;
        }

        bool roomPaused = _applied is null || !_applied.RoomPlays;
        return _room.RequestTransportAsync("seek", sourceSeconds, roomPaused, intent);
    }

    public async ValueTask DisposeAsync()
    {
        _room.CommandReceived -= OnCommand;
        _room.SnapshotChanged -= OnSnapshot;
        await _life.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _engine.SetRate(1);
        _life.Dispose();
    }

    private async Task StartSelectionAsync(RoomSnapshot room, CancellationToken cancellationToken)
    {
        if (room.SelectedContentId is not { } content)
        {
            return;
        }

        lock (_lock)
        {
            _revision = room.SelectionRevision;
            _pending = null;
            _applied = null;
            _attachedSession = null;
            _seenCommands.Clear();
        }

        await _controller.StartAsync(new PlayRequest(content)
        {
            FileId = room.SelectedFileId,
            StartPositionSeconds = Math.Max(0, room.AnchorPositionSeconds),
            StartPaused = true,
            PinFile = true,
        }, cancellationToken).ConfigureAwait(false);
    }

    private void OnSnapshot(object? sender, RoomSnapshot room)
    {
        if (!room.IsPlaying)
        {
            LeftPlayback?.Invoke(this, EventArgs.Empty);
            return;
        }

        // A new title (or source fallback) in the same party: restart on the new file.
        if (room.SelectionRevision != Volatile.Read(ref _revision) && !_restarting)
        {
            _restarting = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    await _controller.StopAsync(_life.Token).ConfigureAwait(false);
                    await StartSelectionAsync(room, _life.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                finally
                {
                    _restarting = false;
                }
            });
        }
    }

    private void OnCommand(object? sender, TransportCommand command)
    {
        lock (_lock)
        {
            if (command.SelectionRevision != _revision || !_seenCommands.Add(command.CommandId))
            {
                return;
            }

            if (command.SessionId is { } target && target != _controller.SessionId)
            {
                return; // aimed at another member
            }

            _pending = command; // a newer command replaces one still waiting
        }
    }

    private async Task LoopAsync()
    {
        using var timer = new PeriodicTimer(Tick, _time);
        while (await timer.WaitForNextTickAsync(_life.Token).ConfigureAwait(false))
        {
            try
            {
                await StepAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One bad step must not stop synchronisation.
            }
        }
    }

    private async Task StepAsync()
    {
        DateTimeOffset now = _time.GetUtcNow();
        string? session = _controller.SessionId;
        RoomSnapshot room = _room.Room;
        if (session is null || !_room.IsConnected || _restarting || _controller.Plan is null)
        {
            return;
        }

        // 1. Attach this playback session to the room (once per socket epoch), until the snapshot echoes it.
        if (_attachedEpoch != _room.Epoch || _attachedSession != session)
        {
            _attachedEpoch = _room.Epoch;
            _attachedSession = session;
            _lastAttachSent = DateTimeOffset.MinValue;
        }

        if (room.AttachedSessionId != session)
        {
            if (now - _lastAttachSent >= AttachResend)
            {
                _lastAttachSent = now;
                await _room.AttachAsync(session).ConfigureAwait(false);
            }

            return; // report nothing until attached
        }

        // 2. Execute a scheduled command at its time on the server clock (never guess the clock).
        if (_room.Clock.ServerNow is not { } serverNow)
        {
            return;
        }

        TransportCommand? due = null;
        lock (_lock)
        {
            if (_pending is { } p && (serverNow >= p.ExecuteAt || p.ExecuteAt - serverNow > MaxLead))
            {
                due = p;
                _pending = null;
            }
        }

        if (due is not null)
        {
            await ExecuteAsync(due, serverNow).ConfigureAwait(false);
            _appliedAt = now;
            _reportHoldUntil = now + TimeSpan.FromMilliseconds(250);
            return;
        }

        TransportCommand? applied = _applied;

        // 3. Readiness barrier: while the room waits, say we're ready (paused at the right place).
        bool waiting = applied?.PlaybackState == "waiting" || room.PlaybackState == "waiting";
        bool catchingUp = room.IsPlaying && (room.SelfIgnoreWait == true || room.Self?.IsBuffering == true);
        if ((waiting || catchingUp) && room.Self?.IsReady != true && !_engine.IsStalled && now - _lastReady >= ReadyEvery)
        {
            _lastReady = now;
            double pos = _controller.SourcePosition;
            await _room.ReportReadyAsync(session, pos, _engine.IsPaused, applied?.CommandId).ConfigureAwait(false);
            await _room.ReportStateAsync(session, pos, _engine.IsPaused, applied?.CommandId, isReady: true).ConfigureAwait(false);
            return;
        }

        // 4. Buffering: after 2 s stalled while the room plays, tell the room once.
        if (_engine.IsStalled && applied?.RoomPlays == true)
        {
            _stalledSince ??= now;
            if (!_bufferingSent && now - _stalledSince >= BufferingGrace)
            {
                _bufferingSent = true;
                await _room.ReportBufferingAsync(session, _controller.SourcePosition).ConfigureAwait(false);
            }

            return;
        }

        _stalledSince = null;
        _bufferingSent = false;

        // 5. Drift correction while the room plays.
        if (applied?.RoomPlays == true && !_engine.IsPaused && now - _appliedAt >= DriftSettle && now - _lastDrift >= DriftEvery)
        {
            _lastDrift = now;
            double drift = applied.PositionAt(serverNow) - _controller.SourcePosition;
            CatchupDecision decision = RoomCatchup.ForLoop(drift, _nudging);
            switch (decision.Kind)
            {
                case CatchupKind.Rate:
                    _nudging = true;
                    _engine.SetRate(decision.Rate);
                    break;
                case CatchupKind.Seek:
                    _nudging = false;
                    _engine.SetRate(1);
                    await _controller.SeekAsync(applied.PositionAt(serverNow)).ConfigureAwait(false);
                    _appliedAt = now;
                    break;
                default:
                    if (_nudging)
                    {
                        _nudging = false;
                        _engine.SetRate(1);
                    }

                    break;
            }
        }

        // 6. Regular state report (observed state, naming the last command once it has settled).
        if (now >= _reportHoldUntil && now - _lastReport >= ReportEvery && room.UpNext is null)
        {
            _lastReport = now;
            await _room.ReportStateAsync(session, _controller.SourcePosition, _engine.IsPaused, applied?.CommandId, isReady: null)
                .ConfigureAwait(false);
        }
    }

    private async Task ExecuteAsync(TransportCommand command, DateTimeOffset serverNow)
    {
        double target = command.PositionAt(serverNow);
        double local = _controller.SourcePosition;
        bool advancing = !_engine.IsPaused && !_engine.IsStalled;
        bool buffered = _controller.Plan is { } plan && _engine.IsBuffered(plan.Timeline.ToPlayer(target));
        CatchupDecision decision = RoomCatchup.ForCommand(command.Action, command.RoomPlays, advancing, _room.Room.IsHost, target, local, buffered);

        _nudging = false;
        _engine.SetRate(1);
        if (decision.Kind == CatchupKind.Seek)
        {
            await _controller.SeekAsync(decision.SeekTo).ConfigureAwait(false);
        }
        else if (decision.Kind == CatchupKind.Rate)
        {
            _nudging = true;
            _engine.SetRate(decision.Rate);
        }

        // Pause stays paused; play plays unless the room is still waiting for everyone.
        _engine.SetPaused(!(command.Action != "pause" && command.PlaybackState != "waiting"));
        _applied = command;
    }
}
