using System.Globalization;

namespace Veyra.Core.Playback;

/// <summary>A subtitle track as the default-selection rules see it.</summary>
public sealed record SubtitleCandidate(
    int Index,
    string? Language,
    string? Codec,
    string? Source,
    string? Label,
    bool Forced,
    bool HearingImpaired,
    bool BurnInOnly = false,
    bool Unplayable = false);

/// <summary>The remembered subtitle choice for a series (<c>effective_subtitle_track_signature</c>).</summary>
public sealed record SubtitleTrackSignature(
    string? Source,
    string? Language,
    string? Codec,
    string? Label,
    bool Forced,
    bool HearingImpaired);

/// <summary>
/// Silo's cross-client default subtitle selection. A port of the web resolver
/// (<c>web/src/player/utils/subtitleSort.ts</c>), which Silo's CI checks against
/// <c>contracts/playback/subtitle-selection-conformance.json</c>; Veyra's tests run the same cases.
/// </summary>
public static class SubtitleResolver
{
    private const string Undetermined = "und";
    private const string UntaggedLanguage = "unknown";

    private static readonly HashSet<string> PgsCodecs = ["pgs", "pgssub", "hdmv_pgs_subtitle"];
    private static readonly HashSet<string> BitmapCodecs =
        ["pgs", "pgssub", "hdmv_pgs_subtitle", "dvd_subtitle", "dvdsub", "vobsub", "dvb_subtitle", "dvbsub", "dvb_teletext"];
    private static readonly HashSet<string> TextCodecs =
        ["srt", "subrip", "vtt", "webvtt", "ass", "ssa", "mov_text", "tx3g", "eia_608", "eia608", "cea_608", "cea608"];

    /// <summary>
    /// The track index to select when playback starts, or null for subtitles off.
    /// </summary>
    /// <param name="mode"><c>auto</c>, <c>always</c> or <c>off</c> (blank means auto).</param>
    /// <param name="preferredLanguage">Null when none is set; empty string means "no subtitles".</param>
    /// <param name="audioLanguage">Language of the audio that will play; null or <c>und</c> when unknown.</param>
    public static int? Resolve(
        string? mode,
        IReadOnlyList<SubtitleCandidate> tracks,
        string? preferredLanguage,
        string? audioLanguage,
        bool showForcedSubtitles,
        SubtitleTrackSignature? signature = null,
        int? currentTrackIndex = null)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        var playable = tracks.Where(t => !t.Unplayable && IsDeliverable(t.Codec)).ToList();
        if (playable.Count == 0)
        {
            return null;
        }

        string? preferredSubtitleLanguage = ConcreteLanguage(preferredLanguage);
        string? audioLang = ConcreteLanguage(audioLanguage);
        int? ForcedForAudio() => showForcedSubtitles ? FindForced(playable, audioLang) : null;

        switch (string.IsNullOrWhiteSpace(mode) ? "auto" : mode.Trim().ToLowerInvariant())
        {
            case "off":
                return ForcedForAudio();

            case "always":
            {
                if (ExactSignatureMatch(playable, signature, currentTrackIndex) is { } exact)
                {
                    return exact;
                }

                if (string.IsNullOrEmpty(preferredLanguage))
                {
                    return null;
                }

                int match = FindPreferredWithSignature(playable, preferredLanguage, signature);
                return match >= 0 ? match : null;
            }

            case "auto":
            {
                if (ExactSignatureMatch(playable, signature, currentTrackIndex) is { } exact)
                {
                    return exact;
                }

                if (preferredLanguage is not null && preferredLanguage.Length == 0)
                {
                    return null;
                }

                if (preferredSubtitleLanguage is null || SameLanguageCode(audioLang, preferredSubtitleLanguage))
                {
                    return ForcedForAudio();
                }

                int match = FindPreferredWithSignature(playable, preferredSubtitleLanguage, signature);
                return match >= 0 ? match : ForcedForAudio();
            }

            default:
                return null;
        }
    }

    /// <summary>Best track for a language: exact tag, then bare language, then another variant.</summary>
    public static int FindPreferred(IEnumerable<SubtitleCandidate> tracks, string language)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        int bestIndex = -1;
        int bestRank = 3;
        int bestPriority = int.MaxValue;
        foreach (SubtitleCandidate track in tracks)
        {
            int rank = LanguageMatchRank(track.Language, language);
            if (rank < 0)
            {
                continue;
            }

            int priority = Priority(track);
            if (rank < bestRank || (rank == bestRank && priority < bestPriority))
            {
                bestRank = rank;
                bestPriority = priority;
                bestIndex = track.Index;
            }
        }

        return bestIndex;
    }

    public static bool IsBitmapCodec(string? codec) => codec is not null && BitmapCodecs.Contains(codec.ToLowerInvariant());

    public static bool IsDeliverable(string? codec)
    {
        if (string.IsNullOrWhiteSpace(codec))
        {
            return true;
        }

        string c = codec.Trim().ToLowerInvariant();
        return TextCodecs.Contains(c) || BitmapCodecs.Contains(c);
    }

    /// <summary>Whether selecting the track makes the server burn it into the video.</summary>
    public static bool NeedsBurnIn(SubtitleCandidate track)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (track.BurnInOnly)
        {
            return true;
        }

        if (!IsBitmapCodec(track.Codec))
        {
            return false;
        }

        bool drawnByPlayer = PgsCodecs.Contains(track.Codec!.ToLowerInvariant()) && (track.Source ?? "embedded") == "embedded";
        return !drawnByPlayer;
    }

    /// <summary>Lower is better; each weight outranks every lower tier combined.</summary>
    private static int Priority(SubtitleCandidate track) =>
        (NeedsBurnIn(track) ? 32 : 0) +
        (track.Forced ? 16 : 0) +
        (track.HearingImpaired ? 8 : 0) +
        (IsBitmapCodec(track.Codec) ? 4 : 0) +
        SourcePriority(track.Source);

    private static int SourcePriority(string? source) => (source ?? "embedded") switch
    {
        "external" => 1,
        "downloaded" => 2,
        _ => 0,
    };

    private static int? FindForced(List<SubtitleCandidate> tracks, string? language)
    {
        if (string.IsNullOrEmpty(language))
        {
            return null;
        }

        int match = FindPreferred(tracks.Where(t => t.Forced), language);
        return match >= 0 ? match : null;
    }

    private static int FindPreferredWithSignature(List<SubtitleCandidate> tracks, string language, SubtitleTrackSignature? signature)
    {
        SubtitleCandidate? best = null;
        int bestScore = -1;
        int bestRank = 3;
        int bestPriority = int.MaxValue;
        foreach (SubtitleCandidate track in tracks)
        {
            int rank = LanguageMatchRank(track.Language, language);
            if (rank < 0)
            {
                continue;
            }

            int priority = Priority(track);
            int score = SignatureScore(track, signature);
            if (best is null || rank < bestRank ||
                (rank == bestRank && (score > bestScore || (score == bestScore && priority < bestPriority))))
            {
                best = track;
                bestScore = score;
                bestRank = rank;
                bestPriority = priority;
            }
        }

        return best?.Index ?? -1;
    }

    private static int? ExactSignatureMatch(List<SubtitleCandidate> tracks, SubtitleTrackSignature? signature, int? currentIndex)
    {
        if (signature is null)
        {
            return null;
        }

        int? first = null;
        int? unnamed = null;
        foreach (SubtitleCandidate track in tracks)
        {
            if (!MatchesSignature(track, signature))
            {
                continue;
            }

            if (track.Index == currentIndex)
            {
                return track.Index;
            }

            first ??= track.Index;
            if (Norm(track.Label).Length == 0)
            {
                unnamed ??= track.Index;
            }
        }

        return unnamed ?? first;
    }

    private static bool MatchesSignature(SubtitleCandidate track, SubtitleTrackSignature s) =>
        Norm(track.Source) == Norm(s.Source) &&
        SignatureLanguage(track.Language) == SignatureLanguage(s.Language) &&
        Norm(track.Codec) == Norm(s.Codec) &&
        (Norm(s.Label).Length == 0 || Norm(track.Label) == Norm(s.Label)) &&
        track.Forced == s.Forced &&
        track.HearingImpaired == s.HearingImpaired;

    private static int SignatureScore(SubtitleCandidate track, SubtitleTrackSignature? s)
    {
        if (s is null)
        {
            return 0;
        }

        int score = 0;
        if (Norm(track.Source) == Norm(s.Source))
        {
            score += 4;
        }

        if (track.Forced == s.Forced)
        {
            score += 2;
        }

        if (track.HearingImpaired == s.HearingImpaired)
        {
            score += 2;
        }

        if (Norm(track.Codec) == Norm(s.Codec))
        {
            score += 1;
        }

        if (Norm(track.Label) == Norm(s.Label))
        {
            score += 1;
        }

        return score;
    }

    private static string SignatureLanguage(string? value)
    {
        string n = Norm(value);
        return n == UntaggedLanguage ? string.Empty : n;
    }

    private static string Norm(string? value) => (value ?? string.Empty).Trim().ToLowerInvariant();

    private static string? ConcreteLanguage(string? value)
    {
        string n = Norm(value);
        return n.Length == 0 || n == Undetermined || n == "x-silo-original" || n == "original" ? null : n;
    }

    private static bool SameLanguageCode(string? a, string? b)
    {
        string left = LanguageTags.BaseLanguage(ConcreteLanguage(a));
        string right = LanguageTags.BaseLanguage(ConcreteLanguage(b));
        return left.Length > 0 && left == right;
    }

    private static int LanguageMatchRank(string? candidate, string preferred)
    {
        string? candidateTag = LanguageTags.Canonical(candidate);
        string? preferredTag = LanguageTags.Canonical(preferred);
        if (candidateTag is null || preferredTag is null)
        {
            return -1;
        }

        if (candidateTag == preferredTag)
        {
            return 0;
        }

        if (LanguageTags.BaseLanguage(candidateTag) != LanguageTags.BaseLanguage(preferredTag))
        {
            return -1;
        }

        return candidateTag.Contains('-', StringComparison.Ordinal) ? 2 : 1;
    }
}

/// <summary>BCP 47 helpers matching the browser's <c>Intl.Locale</c> canonicalisation closely enough for track matching.</summary>
public static class LanguageTags
{
    private static readonly Dictionary<string, string> NameAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["arabic"] = "ar",
        ["english"] = "en",
        ["spanish"] = "es",
        ["french"] = "fr",
        ["german"] = "de",
        ["portuguese"] = "pt",
        ["brazilian portuguese"] = "pt-BR",
        ["portuguese (brazil)"] = "pt-BR",
        ["chinese (traditional)"] = "zh-Hant",
        ["traditional chinese"] = "zh-Hant",
    };

    // ISO 639-2/B bibliographic codes that CultureInfo does not know (it uses 639-2/T).
    private static readonly Dictionary<string, string> Bibliographic = new(StringComparer.OrdinalIgnoreCase)
    {
        ["alb"] = "sq", ["arm"] = "hy", ["baq"] = "eu", ["bur"] = "my", ["chi"] = "zh", ["cze"] = "cs",
        ["dut"] = "nl", ["fre"] = "fr", ["geo"] = "ka", ["ger"] = "de", ["gre"] = "el", ["ice"] = "is",
        ["mac"] = "mk", ["mao"] = "mi", ["may"] = "ms", ["per"] = "fa", ["rum"] = "ro", ["slo"] = "sk",
        ["tib"] = "bo", ["wel"] = "cy",
    };

    private static readonly Lazy<Dictionary<string, string>> ThreeToTwo = new(() =>
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (CultureInfo culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            string three = culture.ThreeLetterISOLanguageName;
            string two = culture.TwoLetterISOLanguageName;
            if (three.Length == 3 && two.Length == 2)
            {
                map.TryAdd(three, two);
            }
        }

        foreach (KeyValuePair<string, string> b in Bibliographic)
        {
            map.TryAdd(b.Key, b.Value);
        }

        return map;
    });

    /// <summary>Canonical tag (<c>en</c>, <c>pt-BR</c>, <c>zh-Hant</c>), or null when not a language tag.</summary>
    public static string? Canonical(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (NameAliases.TryGetValue(trimmed, out string? alias))
        {
            trimmed = alias;
        }

        if (trimmed.Length == 0)
        {
            return null;
        }

        string[] parts = trimmed.Replace('_', '-').Split('-', StringSplitOptions.RemoveEmptyEntries);
        string language = parts[0].ToLowerInvariant();
        if (language.Length is < 2 or > 3 || !language.All(char.IsAsciiLetter))
        {
            return null;
        }

        if (language.Length == 3 && ThreeToTwo.Value.TryGetValue(language, out string? two))
        {
            language = two;
        }

        var result = new List<string> { language };
        foreach (string part in parts.Skip(1))
        {
            if (part.Length == 4 && part.All(char.IsAsciiLetter))
            {
                result.Add(char.ToUpperInvariant(part[0]) + part[1..].ToLowerInvariant());
            }
            else if ((part.Length == 2 && part.All(char.IsAsciiLetter)) || (part.Length == 3 && part.All(char.IsAsciiDigit)))
            {
                result.Add(part.ToUpperInvariant());
            }
            else if (part.All(char.IsAsciiLetterOrDigit))
            {
                result.Add(part.ToLowerInvariant());
            }
            else
            {
                return null;
            }
        }

        return string.Join('-', result);
    }

    /// <summary>The primary language subtag of a canonical tag ("pt-BR" → "pt"), or "" when unknown.</summary>
    public static string BaseLanguage(string? value)
    {
        string? canonical = Canonical(value);
        return canonical is null ? string.Empty : canonical.Split('-')[0];
    }
}
