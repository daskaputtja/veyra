namespace Veyra.Core.Playback;

/// <summary>One display mode: resolution and refresh rate in hertz (59.94, not 59).</summary>
public sealed record DisplayMode(int Width, int Height, double RefreshHz)
{
    /// <summary>
    /// The refresh rate Windows means by a whole-number <c>dmDisplayFrequency</c>. Windows reports NTSC rates
    /// one below the nominal rate (23 for 23.976, 59 for 59.94, 119 for 119.88), so those map to N/1.001.
    /// </summary>
    public static double FromWindowsFrequency(int hz) =>
        hz > 1 && ((hz + 1) % 24 == 0 || (hz + 1) % 30 == 0) ? (hz + 1) / 1.001 : hz;

    public override string ToString() =>
        $"{Width}x{Height} @ {RefreshHz.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} Hz";
}

/// <summary>How the player may change the display's refresh rate to suit a video.</summary>
public enum RefreshRateMatching
{
    /// <summary>Never change the refresh rate.</summary>
    Off,

    /// <summary>Prefer the video's own rate (24 Hz for a film): what TVs want for judder-free film modes.</summary>
    ExactRate,

    /// <summary>Prefer the highest rate that is a whole multiple of the video's (120 Hz for a film): best for monitors.</summary>
    HighestMultiple,
}

/// <summary>Picks a display mode whose refresh rate is a whole multiple of the video's frame rate.</summary>
public static class RefreshRateMatcher
{
    /// <summary>
    /// Relative tolerance for "is a whole multiple". 23.976 and 24 differ by 0.1%, so this must stay well
    /// under that, yet allow servers that round 23.976 to 23.98 (0.017%).
    /// </summary>
    public const double Tolerance = 0.0005;

    /// <summary>
    /// Relative tolerance for the fallback "nearly a whole multiple": covers the 0.1% NTSC gap, so 23.976 fps
    /// can use 120 Hz (one repeated frame every ~42 s) on monitors that offer no 119.88 Hz mode. Far better
    /// than a rate like 180 Hz, which is 7.5 × 23.976 and judders on every pan.
    /// </summary>
    public const double NearTolerance = 0.0015;

    /// <summary>
    /// Returns the mode to switch to, or <c>null</c> to leave the display alone: matching is off, the frame
    /// rate is unknown or implausible, the display is already at the preferred rate (with
    /// <see cref="RefreshRateMatching.HighestMultiple"/>, at any rate that fits), or no mode at the current
    /// resolution fits. Exact multiples always win; only when there are none does a near multiple (within
    /// <see cref="NearTolerance"/>) count. Only the refresh rate changes, never the resolution.
    /// </summary>
    public static DisplayMode? Choose(RefreshRateMatching matching, double? videoFps, DisplayMode current, IEnumerable<DisplayMode> available)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(available);
        if (matching == RefreshRateMatching.Off || videoFps is not { } fps || double.IsNaN(fps) || fps < 10 || fps > 144)
        {
            return null;
        }

        List<DisplayMode> sameSize = available.Where(m => m.Width == current.Width && m.Height == current.Height).ToList();
        return Pick(matching, fps, current, sameSize, Tolerance) is { } exact
            ? (exact.Found ? exact.Mode : null)
            : Pick(matching, fps, current, sameSize, NearTolerance)?.Mode;
    }

    /// <summary>
    /// Picks among modes that fit within <paramref name="tolerance"/>. Returns null if none fits (so the caller may
    /// try a looser tolerance), or a result whose mode is null when the display is already where it should be.
    /// </summary>
    private static (bool Found, DisplayMode? Mode)? Pick(RefreshRateMatching matching, double fps, DisplayMode current,
        List<DisplayMode> modes, double tolerance)
    {
        var candidates = modes
            .Select(m => (Mode: m, K: Multiple(m.RefreshHz, fps, tolerance)))
            .Where(c => c.K is not null)
            .ToList();
        bool currentFits = Multiple(current.RefreshHz, fps, tolerance) is not null;
        if (candidates.Count == 0)
        {
            return currentFits ? (false, null) : null;
        }

        // For monitors any fitting rate will do, so a rate that already fits is never worth a blank screen.
        if (matching == RefreshRateMatching.HighestMultiple && currentFits)
        {
            return (false, null);
        }

        DisplayMode best = matching == RefreshRateMatching.ExactRate
            ? candidates.OrderBy(c => c.K).ThenByDescending(c => c.Mode.RefreshHz).First().Mode
            : candidates.OrderByDescending(c => c.Mode.RefreshHz).First().Mode;
        return Math.Abs(best.RefreshHz - current.RefreshHz) <= current.RefreshHz * Tolerance ? (false, null) : (true, best);
    }

    /// <summary>The whole number <c>k</c> with <c>refresh ≈ k × fps</c> (within <see cref="Tolerance"/>), or null.</summary>
    public static int? Multiple(double refreshHz, double fps) => Multiple(refreshHz, fps, Tolerance);

    private static int? Multiple(double refreshHz, double fps, double tolerance)
    {
        if (refreshHz <= 0 || fps <= 0)
        {
            return null;
        }

        int k = (int)Math.Round(refreshHz / fps);
        return k >= 1 && Math.Abs(refreshHz - (k * fps)) <= refreshHz * tolerance ? k : null;
    }
}

/// <summary>How the player may switch Windows HDR on for HDR videos.</summary>
public enum HdrSwitching
{
    /// <summary>Leave Windows HDR as it is; HDR videos are tone-mapped when it is off.</summary>
    Off,

    /// <summary>Turn Windows HDR on for HDR videos, and off again afterwards if it was off.</summary>
    Auto,
}

public static class DynamicRanges
{
    /// <summary>True for a Silo dynamic range (or mpv transfer) that needs an HDR display to look right.</summary>
    public static bool IsHdr(string? range) =>
        (range ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "" or "sdr" or "unknown" => false,
            "hdr10" or "hdr10_plus" or "hdr10+" or "hdr10plus" or "hlg" or "pq" or "hdr" or
                "dolby_vision" or "dv" or "dovi" => true,
            var other => other.StartsWith("hdr", StringComparison.Ordinal) || other.StartsWith("dolby", StringComparison.Ordinal),
        };

    /// <summary>The range of what the player will actually receive: the effective recipe, else the source.</summary>
    public static string? OfPlan(PlaybackPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.EffectiveRecipe?.DynamicRange is { Length: > 0 } effective ? effective : plan.Source?.DynamicRange;
    }
}
