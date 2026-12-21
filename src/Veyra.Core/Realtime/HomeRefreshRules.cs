namespace Veyra.Core.Realtime;

/// <summary>
/// Which events change what Home shows, and how soon to re-read it. Silo's events carry ids and state, not rows, so a
/// relevant event schedules a fresh read of the Home sections; the delays batch bursts (a scan, a binge's heartbeats).
/// </summary>
public static class HomeRefreshRules
{
    /// <summary>The channels Home listens to.</summary>
    public static IReadOnlyList<string> Channels { get; } = ["user_state", "catalog"];

    /// <summary>A playback stopped: Continue Watching and Next Up change now (Silo's web client waits 600 ms).</summary>
    public static readonly TimeSpan PlaybackStopped = TimeSpan.FromMilliseconds(600);

    /// <summary>Watched, favourite, watchlist, dismissal or "not interested" changed, here or on another device.</summary>
    public static readonly TimeSpan StateChanged = TimeSpan.FromSeconds(1);

    /// <summary>Progress from a playback still running somewhere: batch the heartbeats (Silo's web client: 30 s).</summary>
    public static readonly TimeSpan ProgressChanged = TimeSpan.FromSeconds(30);

    /// <summary>New titles arrived in a library.</summary>
    public static readonly TimeSpan ItemsAdded = TimeSpan.FromSeconds(3);

    /// <summary>Metadata or artwork edits, removals: often in bursts during a scan.</summary>
    public static readonly TimeSpan CatalogChanged = TimeSpan.FromSeconds(15);

    /// <summary>How long after <paramref name="e"/> Home should be re-read, or null when Home doesn't show it.</summary>
    public static TimeSpan? DelayFor(RealtimeEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e.Channel switch
        {
            "user_state" when e.Name == "user_state.changed" => e.Text("change") switch
            {
                "progress" => e.Flag("playback_stopped") ? PlaybackStopped : ProgressChanged,
                "download" or null => null,
                _ => StateChanged,
            },
            "catalog" => e.Name switch
            {
                "library.item_added" => ItemsAdded,
                "catalog.item.changed" => e.Text("change") == "added" ? ItemsAdded : CatalogChanged,
                "catalog.library.changed" or "library.changed" => CatalogChanged,

                // metadata.updated always travels with catalog.item.changed, which already counts.
                _ => null,
            },
            _ => null,
        };
    }
}

/// <summary>
/// One pending Home re-read. A new request can only bring it forward, never push it back, so a steady stream of events
/// (heartbeats, a scan) still produces a refresh on time instead of postponing it forever.
/// </summary>
public sealed class RefreshSchedule
{
    private readonly object _lock = new();

    /// <summary>When the pending refresh is due, or null when none is.</summary>
    public DateTimeOffset? DueAt { get; private set; }

    /// <summary>Asks for a refresh within <paramref name="delay"/>. Returns true when the due time moved.</summary>
    public bool Request(DateTimeOffset now, TimeSpan delay)
    {
        lock (_lock)
        {
            DateTimeOffset due = now + delay;
            if (DueAt is { } current && current <= due)
            {
                return false;
            }

            DueAt = due;
            return true;
        }
    }

    /// <summary>Takes the pending refresh when it is due.</summary>
    public bool TryTake(DateTimeOffset now)
    {
        lock (_lock)
        {
            if (DueAt is { } due && due <= now)
            {
                DueAt = null;
                return true;
            }

            return false;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            DueAt = null;
        }
    }
}
