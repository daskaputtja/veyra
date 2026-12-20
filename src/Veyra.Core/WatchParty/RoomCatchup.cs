namespace Veyra.Core.WatchParty;

public enum CatchupKind
{
    None,
    Seek,
    Rate,
}

/// <summary>What to do to line this player up with the room.</summary>
public readonly record struct CatchupDecision(CatchupKind Kind, double SeekTo = 0, double Rate = 1.0);

/// <summary>
/// Silo's drift rules: ignore tiny differences, nudge playback speed slightly to close small gaps,
/// and seek only for large ones (sooner for the host, whose position matters most).
/// Drift is the room position minus ours: positive means we are behind.
/// </summary>
public static class RoomCatchup
{
    public const double Deadband = 0.4;
    public const double Settle = 0.1;
    public const double HardSeek = 5;
    public const double HostCommandSeek = 2;
    public const double PausedSeek = 1;

    /// <summary>Decision when a transport command executes.</summary>
    public static CatchupDecision ForCommand(string action, bool roomPlays, bool advancing, bool isHost, double target, double local, bool targetBuffered)
    {
        double drift = target - local;
        double abs = Math.Abs(drift);
        double hard = isHost ? HostCommandSeek : HardSeek;
        if (action == "seek")
        {
            return new(CatchupKind.Seek, target);
        }

        if (action == "play" && roomPlays && advancing)
        {
            if (abs <= Deadband)
            {
                return new(CatchupKind.None);
            }

            if (abs > hard || (abs > PausedSeek && targetBuffered))
            {
                return new(CatchupKind.Seek, target);
            }

            return new(CatchupKind.Rate, Rate: RateFor(drift));
        }

        // Pausing, or playing from rest: line up by seeking when it's worth it.
        return abs > hard || (abs > PausedSeek && targetBuffered) ? new(CatchupKind.Seek, target) : new(CatchupKind.None);
    }

    /// <summary>
    /// The continuous loop (every 0.5 s while the room plays): start a nudge beyond the deadband and keep
    /// it until within the settle band; never seeks while speed correction is possible.
    /// </summary>
    public static CatchupDecision ForLoop(double drift, bool nudging)
    {
        double abs = Math.Abs(drift);
        if (abs > HardSeek)
        {
            return new(CatchupKind.Seek);
        }

        if (abs > Deadband || (nudging && abs > Settle))
        {
            return new(CatchupKind.Rate, Rate: RateFor(drift));
        }

        return new(CatchupKind.None, Rate: 1.0);
    }

    /// <summary>1 ± clamp(|drift|/25, 1%..4%), in 0.5% steps: faster when behind.</summary>
    public static double RateFor(double drift)
    {
        double magnitude = Math.Clamp(Math.Abs(drift) / 25.0, 0.01, 0.04);
        magnitude = Math.Round(magnitude / 0.005) * 0.005;
        return Math.Round(1 + (Math.Sign(drift) * magnitude), 3);
    }
}
