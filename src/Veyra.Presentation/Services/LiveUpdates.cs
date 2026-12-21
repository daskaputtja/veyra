using Veyra.Core.Http;
using Veyra.Core.Realtime;

namespace Veyra.Presentation.Services;

/// <summary>
/// Tells Home when the server's data behind it changed: new titles, watched state, resume progress. Uses Silo's events
/// socket while it is connected, and falls back to a periodic re-read while it isn't (older server, network trouble).
/// <see cref="HomeChanged"/> fires on a background thread; <see cref="HomeVersion"/> lets a screen that wasn't
/// listening tell, on its return, that it missed a change.
/// </summary>
public sealed class LiveUpdates : IDisposable
{
    /// <summary>How often Home is re-read while no events arrive (no socket).</summary>
    public static readonly TimeSpan FallbackInterval = TimeSpan.FromMinutes(2);

    private readonly Func<SiloClient, EventsConnection> _connect;
    private readonly TimeProvider _time;
    private readonly RefreshSchedule _schedule = new();
    private readonly object _lock = new();
    private EventsConnection? _connection;
    private ITimer? _due;
    private ITimer? _fallback;
    private long _homeVersion;

    public LiveUpdates(Func<SiloClient, EventsConnection>? connect = null, TimeProvider? time = null)
    {
        _connect = connect ?? (client => new EventsConnection(client, HomeRefreshRules.Channels));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Goes up each time <see cref="HomeChanged"/> fires.</summary>
    public long HomeVersion => Interlocked.Read(ref _homeVersion);

    /// <summary>Whether events are arriving as they happen.</summary>
    public bool IsLive => _connection?.IsLive == true;

    /// <summary>Home's data changed (or, without a socket, may have): re-read it if it's on screen. Background thread.</summary>
    public event EventHandler? HomeChanged;

    /// <summary>Starts listening for <paramref name="client"/>'s current profile, replacing any earlier connection.</summary>
    public void Start(SiloClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        Stop();
        EventsConnection connection = _connect(client);
        connection.EventReceived += OnEvent;
        connection.ResyncNeeded += OnResync;
        lock (_lock)
        {
            _connection = connection;
            _due = _time.CreateTimer(_ => OnDue(connection), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _fallback = _time.CreateTimer(_ => OnFallback(connection), null, FallbackInterval, FallbackInterval);
        }

        connection.Start();
    }

    /// <summary>Stops listening (profile left, signed out, server changed).</summary>
    public void Stop()
    {
        EventsConnection? old;
        lock (_lock)
        {
            old = _connection;
            _connection = null;
            _due?.Dispose();
            _fallback?.Dispose();
            _due = null;
            _fallback = null;
            _schedule.Clear();
        }

        if (old is not null)
        {
            old.EventReceived -= OnEvent;
            old.ResyncNeeded -= OnResync;
            _ = old.DisposeAsync().AsTask();
        }
    }

    public void Dispose() => Stop();

    private bool IsCurrent(object? sender)
    {
        lock (_lock)
        {
            return sender is not null && ReferenceEquals(sender, _connection);
        }
    }

    private void OnEvent(object? sender, RealtimeEvent e)
    {
        if (HomeRefreshRules.DelayFor(e) is { } delay && IsCurrent(sender))
        {
            Schedule(delay);
        }
    }

    private void OnResync(object? sender, EventArgs e)
    {
        if (IsCurrent(sender))
        {
            Schedule(TimeSpan.Zero);
        }
    }

    private void Schedule(TimeSpan delay)
    {
        DateTimeOffset now = _time.GetUtcNow();
        lock (_lock)
        {
            if (_schedule.Request(now, delay) && _schedule.DueAt is { } due)
            {
                _due?.Change(Max(due - now, TimeSpan.Zero), Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void OnDue(EventsConnection connection)
    {
        bool fire;
        lock (_lock)
        {
            if (!ReferenceEquals(connection, _connection))
            {
                return;
            }

            DateTimeOffset now = _time.GetUtcNow();
            fire = _schedule.TryTake(now);
            if (!fire && _schedule.DueAt is { } due)
            {
                _due?.Change(Max(due - now, TimeSpan.Zero), Timeout.InfiniteTimeSpan);
            }
        }

        if (fire)
        {
            Bump();
        }
    }

    private void OnFallback(EventsConnection connection)
    {
        if (IsCurrent(connection) && !connection.IsLive)
        {
            Bump();
        }
    }

    private void Bump()
    {
        Interlocked.Increment(ref _homeVersion);
        HomeChanged?.Invoke(this, EventArgs.Empty);
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
