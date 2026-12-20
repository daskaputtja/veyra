using Veyra.Core.Models;

namespace Veyra.Core.Playback;

/// <summary>Profile choice for intro skipping (<c>playback.intro_skip_mode</c>).</summary>
public enum IntroSkipMode
{
    Never,
    Ask,
    Always,
}

/// <summary>What the player should show for markers at the current position.</summary>
public sealed record SkipPrompt(string Kind, double SkipTo, bool Automatic)
{
    public string Label => Kind switch
    {
        "intro" => Automatic ? "Intro skipped" : "Skip intro",
        "recap" => Automatic ? "Recap skipped" : "Skip recap",
        "credits" => Automatic ? "Credits skipped" : "Skip credits",
        "preview" => "Skip preview",
        _ => "Skip",
    };
}

/// <summary>
/// Marker behaviour of Silo's players: inside a range (start &lt;= p &lt; end) offer a skip; in
/// <see cref="IntroSkipMode.Always"/> skip automatically once. A range the viewer dismissed or
/// skipped is resolved for the rest of the session.
/// </summary>
public sealed class MarkerTracker(
    IReadOnlyList<MarkerOccurrence> markers,
    IntroSkipMode introMode,
    IntroSkipMode creditsMode = IntroSkipMode.Ask,
    IntroSkipMode recapMode = IntroSkipMode.Ask)
{
    private readonly HashSet<MarkerOccurrence> _resolved = [];

    /// <summary>The kinds of marker this file has (for the info panel), e.g. "intro", "credits".</summary>
    public IReadOnlyList<string> Kinds => [.. markers.Select(m => m.Kind).Distinct()];

    /// <summary>
    /// Evaluates the position. Returns the prompt to show (or null); when the prompt is automatic the
    /// caller seeks to <see cref="SkipPrompt.SkipTo"/> straight away.
    /// </summary>
    public SkipPrompt? Evaluate(double sourceSeconds)
    {
        MarkerOccurrence? current = markers.FirstOrDefault(m => sourceSeconds >= m.StartSeconds && sourceSeconds < m.EndSeconds);
        if (current is null || _resolved.Contains(current))
        {
            return null;
        }

        IntroSkipMode mode = current.Kind switch
        {
            "intro" => introMode,
            "credits" => creditsMode,
            "recap" => recapMode,
            _ => IntroSkipMode.Ask,
        };

        if (mode == IntroSkipMode.Never)
        {
            return null;
        }

        bool automatic = mode == IntroSkipMode.Always;
        if (automatic)
        {
            _resolved.Add(current);
        }

        return new SkipPrompt(current.Kind, current.EndSeconds, automatic);
    }

    /// <summary>Reads a saved preference ("ask", "always", "never"); anything else means ask.</summary>
    public static IntroSkipMode ParseMode(string? value) => value switch
    {
        "always" => IntroSkipMode.Always,
        "never" => IntroSkipMode.Never,
        _ => IntroSkipMode.Ask,
    };

    /// <summary>The viewer skipped or dismissed the range containing <paramref name="sourceSeconds"/>.</summary>
    public void Resolve(double sourceSeconds)
    {
        foreach (MarkerOccurrence m in markers.Where(m => sourceSeconds >= m.StartSeconds && sourceSeconds < m.EndSeconds))
        {
            _resolved.Add(m);
        }
    }

    /// <summary>Where the final credits begin: the last credits range, merged back across gaps up to 1 s.</summary>
    public double? FinalCreditsStart()
    {
        var credits = markers.Where(m => m.Kind == "credits").OrderBy(m => m.StartSeconds).ToList();
        if (credits.Count == 0)
        {
            return null;
        }

        double start = credits[^1].StartSeconds;
        for (int i = credits.Count - 2; i >= 0; i--)
        {
            if (start - credits[i].EndSeconds <= 1)
            {
                start = credits[i].StartSeconds;
            }
            else
            {
                break;
            }
        }

        return start;
    }
}

/// <summary>Finds the episode after the current one, never rolling from a regular season into specials.</summary>
public static class NextEpisodeResolver
{
    public static Episode? Next(int seasonNumber, int episodeNumber, int? episodeNumberEnd,
        IReadOnlyList<Episode> thisSeason, IReadOnlyList<Episode>? nextSeason)
    {
        ArgumentNullException.ThrowIfNull(thisSeason);
        int last = Math.Max(episodeNumber, episodeNumberEnd ?? episodeNumber);
        Episode? sameSeason = thisSeason
            .Where(e => e.SeasonNumber == seasonNumber && e.EpisodeNumber > last)
            .OrderBy(e => e.EpisodeNumber)
            .FirstOrDefault();
        if (sameSeason is not null)
        {
            return sameSeason;
        }

        if (nextSeason is null || seasonNumber == 0)
        {
            return null;
        }

        return nextSeason
            .Where(e => e.SeasonNumber > seasonNumber)
            .OrderBy(e => e.SeasonNumber).ThenBy(e => e.EpisodeNumber)
            .FirstOrDefault();
    }

    /// <summary>The next regular season after <paramref name="seasonNumber"/>.</summary>
    public static Season? NextSeason(int seasonNumber, IReadOnlyList<Season> seasons)
    {
        ArgumentNullException.ThrowIfNull(seasons);
        return seasons.Where(s => s.SeasonNumber > seasonNumber && s.SeasonNumber > 0 && s.IsSpecials != true)
            .OrderBy(s => s.SeasonNumber)
            .FirstOrDefault();
    }

    /// <summary>When to show the Up Next card: <paramref name="leadSeconds"/> before the end, or at the credits.</summary>
    public static double PromptAt(double durationSeconds, double? finalCreditsStart, double leadSeconds = 30)
    {
        double byLead = Math.Max(0, durationSeconds - leadSeconds);
        return finalCreditsStart is { } credits && credits > durationSeconds * 0.6 ? Math.Min(credits, byLead) : byLead;
    }
}
