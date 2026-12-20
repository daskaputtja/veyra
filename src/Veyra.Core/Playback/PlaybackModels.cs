namespace Veyra.Core.Playback;

public sealed record PlaybackCapabilities(
    string? InstallationId,
    string Revision,
    string State,
    bool Allowed,
    IReadOnlyList<int> ProtocolVersions,
    IReadOnlyList<string> Features,
    IReadOnlyList<string> Deliveries)
{
    public bool SupportsV3 => State == "available" && Allowed && ProtocolVersions.Contains(3) && Features.Contains("playback_plan_v3");

    public bool Has(string feature) => Features.Contains(feature);
}

public sealed record WatchMarker(double StartSeconds, double EndSeconds);

public sealed record MarkerOccurrence(string Kind, double StartSeconds, double EndSeconds, string? ThumbnailUrl);

public sealed record WatchChapter(int Index, string Title, double StartSeconds, double EndSeconds, string? ThumbnailUrl);

public sealed record WatchAudioTrack(
    string? Codec,
    string? Profile,
    int? Channels,
    string? Layout,
    string? Language,
    string? Title,
    string? EmbeddedTitle,
    bool Default)
{
    public string DisplayName
    {
        get
        {
            string name = !string.IsNullOrWhiteSpace(Title) ? Title
                : !string.IsNullOrWhiteSpace(EmbeddedTitle) ? EmbeddedTitle
                : LanguageNames.Display(Language);
            string detail = string.Join(" ", new[] { Codec?.ToUpperInvariant(), Layout ?? (Channels is { } c ? $"{c}ch" : null) }
                .Where(s => !string.IsNullOrEmpty(s)));
            return detail.Length == 0 || name.Contains(detail, StringComparison.OrdinalIgnoreCase) ? name : $"{name} · {detail}";
        }
    }
}

public sealed record WatchSubtitleTrack(
    int? Index,
    string? Codec,
    string? Language,
    string? Title,
    string? EmbeddedTitle,
    bool Forced,
    bool Default,
    bool External,
    bool HearingImpaired);

public sealed record WatchFileVersion
{
    public required string FileId { get; init; }

    public string? Resolution { get; init; }

    public string? CodecVideo { get; init; }

    public string? CodecAudio { get; init; }

    public bool Hdr { get; init; }

    public string? Container { get; init; }

    public long DurationSeconds { get; init; }

    public long Bitrate { get; init; }

    public string? EditionRaw { get; init; }

    public string? EffectiveAudioLanguage { get; init; }

    public int? EffectiveAudioTrackIndex { get; init; }

    public bool TrickplayAvailable { get; init; }

    public IReadOnlyList<WatchAudioTrack> AudioTracks { get; init => field = value ?? []; } = [];

    public IReadOnlyList<WatchSubtitleTrack> SubtitleTracks { get; init => field = value ?? []; } = [];

    public IReadOnlyList<WatchChapter> Chapters { get; init => field = value ?? []; } = [];

    public IReadOnlyList<MarkerOccurrence> MarkerSegments { get; init => field = value ?? []; } = [];

    public WatchMarker? Intro { get; init; }

    public WatchMarker? Credits { get; init; }

    public WatchMarker? Recap { get; init; }

    /// <summary>
    /// Subtitle tracks in Silo's combined ordinal space before a plan exists:
    /// external sidecars first (list order), then embedded (list order).
    /// </summary>
    public IReadOnlyList<SubtitleCandidate> CombinedSubtitleCandidates()
    {
        var ordered = SubtitleTracks.Where(t => t.External).Concat(SubtitleTracks.Where(t => !t.External)).ToList();
        return ordered.Select((t, i) => new SubtitleCandidate(
            i,
            t.Language,
            t.Codec,
            t.External ? "external" : "embedded",
            t.Title ?? t.EmbeddedTitle,
            t.Forced,
            t.HearingImpaired)).ToList();
    }

    /// <summary>Marker ranges in the effective file, falling back to the legacy singular fields.</summary>
    public IReadOnlyList<MarkerOccurrence> AllMarkers()
    {
        if (MarkerSegments.Count > 0)
        {
            return MarkerSegments;
        }

        var legacy = new List<MarkerOccurrence>();
        if (Recap is { } r)
        {
            legacy.Add(new MarkerOccurrence("recap", r.StartSeconds, r.EndSeconds, null));
        }

        if (Intro is { } i)
        {
            legacy.Add(new MarkerOccurrence("intro", i.StartSeconds, i.EndSeconds, null));
        }

        if (Credits is { } c)
        {
            legacy.Add(new MarkerOccurrence("credits", c.StartSeconds, c.EndSeconds, null));
        }

        return legacy;
    }
}

public sealed record WatchUserData(bool Played, double? PositionSeconds, double? DurationSeconds, string? LastFileId);

public sealed record WatchPlaybackVariant(string VariantId, string? DefaultFileId, string? EditionRaw, int PartCount);

public sealed record WatchDetail
{
    public required string ContentId { get; init; }

    public required string Type { get; init; }

    public required string Title { get; init; }

    public string? SeriesId { get; init; }

    public string? SeriesTitle { get; init; }

    public int? SeasonNumber { get; init; }

    public int? EpisodeNumber { get; init; }

    public int? Year { get; init; }

    public string? Overview { get; init; }

    public string? PosterUrl { get; init; }

    public string? BackdropUrl { get; init; }

    public IReadOnlyList<WatchFileVersion> Versions { get; init => field = value ?? []; } = [];

    public IReadOnlyList<WatchPlaybackVariant>? PlaybackVariants { get; init; }

    public WatchUserData? UserData { get; init; }

    public string? EffectiveSubtitleMode { get; init; }

    public string? EffectiveSubtitleLanguage { get; init; }

    public bool? EffectiveShowForcedSubtitles { get; init; }

    public SubtitleTrackSignature? EffectiveSubtitleTrackSignature { get; init; }

    public bool IsEpisode => Type == "episode";

    /// <summary>The version to play: the requested one, else the default variant's file, else the first.</summary>
    public WatchFileVersion? PickVersion(string? fileId) =>
        (fileId is null ? null : Versions.FirstOrDefault(v => v.FileId == fileId))
        ?? (PlaybackVariants is { Count: > 0 } variants && variants[0].DefaultFileId is { } d ? Versions.FirstOrDefault(v => v.FileId == d) : null)
        ?? (Versions.Count > 0 ? Versions[0] : null);

    /// <summary>"Show · S1 · E3 · Title" style heading for the player.</summary>
    public string DisplayTitle => IsEpisode && SeriesTitle is { } series
        ? $"{series} · S{SeasonNumber} · E{EpisodeNumber}"
        : Title;
}

public sealed record StreamV3(string Url, string Protocol, string? Container, string? MimeType, string HeaderRefresh, IReadOnlyDictionary<string, string>? Headers);

public sealed record TimelineV3(
    double SourceStartSeconds,
    double StreamOriginSeconds,
    double PlayerStartSeconds,
    double TimelineOffsetSeconds,
    double? SeekWindowStartSeconds,
    double? SeekWindowEndSeconds,
    bool CanSeekAnywhere,
    string SeekRestoration)
{
    public double ToSource(double player) => player + TimelineOffsetSeconds;

    public double ToPlayer(double source) => source - TimelineOffsetSeconds;

    /// <summary>True when mpv can seek to <paramref name="source"/> itself, without asking the server to re-anchor.</summary>
    public bool CanSeekLocally(double source) =>
        CanSeekAnywhere ||
        (SeekWindowStartSeconds is { } start && SeekWindowEndSeconds is { } end && source >= start && source <= end);
}

public sealed record TrackIdentityV3(string? Id, int? Index);

public sealed record SelectedTracksV3(TrackIdentityV3? Audio, TrackIdentityV3? Subtitle);

public sealed record SubtitleArtifactV3(string Url, string MimeType, string Format, double TimingOriginSeconds);

public sealed record EmbeddedSubtitleV3(int StreamIndex, string? ContainerTrackId);

public sealed record SubtitleInventoryItemV3(
    string TrackId,
    int CombinedIndex,
    string Source,
    string? Codec,
    string? Language,
    string? Label,
    bool Forced,
    bool Default,
    bool HearingImpaired,
    string Delivery,
    bool? Unplayable,
    string? Url,
    string? FontBundleUrl,
    int? StreamIndex,
    string? ContainerTrackId,
    bool? NativeSelectable)
{
    public string DisplayName
    {
        get
        {
            string name = !string.IsNullOrWhiteSpace(Label) ? Label : LanguageNames.Display(Language);
            var tags = new List<string>();
            if (Forced && !name.Contains("forced", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("Forced");
            }

            if (HearingImpaired && !name.Contains("SDH", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("SDH");
            }

            if (Source == "external")
            {
                tags.Add("External");
            }

            return tags.Count == 0 ? name : $"{name} ({string.Join(", ", tags)})";
        }
    }

    public SubtitleCandidate ToCandidate() =>
        new(CombinedIndex, Language, Codec, Source, Label, Forced, HearingImpaired, Delivery == "burn_in_only", Unplayable == true);
}

public sealed record SubtitleDecisionV3(
    string Mode,
    string? TrackId,
    SubtitleArtifactV3? Artifact,
    EmbeddedSubtitleV3? Embedded,
    IReadOnlyList<SubtitleInventoryItemV3> Inventory);

public sealed record AvailableQualityV3(string Label, string? DisplayName, int? Height, int? BitrateKbps, bool PreservesSource);

public sealed record DegradationWarningV3(string Code, string Message);

public sealed record PlaybackSource(
    string MediaFileId,
    double? DurationSeconds,
    string? Container,
    string? VideoCodec,
    int? Width,
    int? Height,
    string? DynamicRange,
    string? AudioCodec,
    int? AudioChannels,
    string? AudioLayout,
    int? BitrateKbps)
{
    public int? BitDepth { get; init; }

    public string? ColorRange { get; init; }

    public double? FrameRate { get; init; }

    public string? VideoProfile { get; init; }

    public int? DolbyVisionProfile { get; init; }

    public bool Hdr10Plus { get; init; }
}

/// <summary>What the server actually sends: equal to the source for direct play, the output format otherwise.</summary>
public sealed record EffectiveRecipeV3
{
    public string? VideoCodec { get; init; }

    public string? AudioCodec { get; init; }

    public int? AudioChannels { get; init; }

    public string? AudioLayout { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    public string? DynamicRange { get; init; }

    public int? BitrateKbps { get; init; }

    public string? SegmentContainer { get; init; }
}

public sealed record PlaybackPlan
{
    public required string PlanId { get; init; }

    public required string PlanAttemptKey { get; init; }

    public string? SessionId { get; init; }

    public required string Delivery { get; init; }

    public required StreamV3 Stream { get; init; }

    public required TimelineV3 Timeline { get; init; }

    public SelectedTracksV3? SelectedTracks { get; init; }

    public required SubtitleDecisionV3 Subtitle { get; init; }

    public IReadOnlyList<AvailableQualityV3> AvailableQualities { get; init => field = value ?? []; } = [];

    public string? ActiveQuality { get; init; }

    public IReadOnlyList<DegradationWarningV3> DegradationWarnings { get; init => field = value ?? []; } = [];

    public string? DecisionReason { get; init; }

    public required string EffectiveMediaFileId { get; init; }

    public PlaybackSource? Source { get; init; }

    public EffectiveRecipeV3? EffectiveRecipe { get; init; }

    public bool IsDirect => Delivery == "original_http";

    /// <summary>"Direct play", "Direct stream (remux)" or "Transcoding", for the info panel.</summary>
    public string DeliveryLabel => Delivery switch
    {
        "original_http" => "Direct play",
        "server_remux_progressive" or "server_remux_hls" => "Direct stream (remux)",
        "server_transcode_hls" => "Transcoding",
        _ => Delivery,
    };
}

public sealed record TerminalV3(string Reason, string Message, bool Retryable);

public sealed record PlaybackDecision(string Outcome, string? SessionId, PlaybackPlan? PlaybackPlan, TerminalV3? Terminal)
{
    public bool IsPlayable => Outcome == "playable" && PlaybackPlan is not null;
}

public sealed record PlaybackAccepted(long Sequence, double Position, bool IsPaused);

public sealed record PlaybackMutation(string Outcome, PlaybackAccepted? Accepted, string? StopId, string? HistoryId);

public sealed record WatchTrickplaySheet(int Index, string Url);

public sealed record WatchTrickplay(
    string FileId,
    int IntervalMs,
    int ThumbnailWidth,
    int ThumbnailHeight,
    int TileColumns,
    int TileRows,
    int ThumbnailCount,
    IReadOnlyList<WatchTrickplaySheet> Sheets,
    DateTimeOffset ExpiresAt)
{
    /// <summary>Which sheet and pixel rectangle shows the frame for <paramref name="sourceSeconds"/>.</summary>
    public TrickplayTile? TileAt(double sourceSeconds)
    {
        if (ThumbnailCount <= 0 || IntervalMs <= 0 || TileColumns <= 0 || TileRows <= 0)
        {
            return null;
        }

        int i = (int)Math.Clamp(Math.Floor(sourceSeconds * 1000 / IntervalMs), 0, ThumbnailCount - 1);
        int perSheet = TileColumns * TileRows;
        int sheetIndex = i / perSheet;
        WatchTrickplaySheet? sheet = Sheets.FirstOrDefault(s => s.Index == sheetIndex);
        if (sheet is null)
        {
            return null;
        }

        int within = i % perSheet;
        return new TrickplayTile(sheet.Url, within % TileColumns * ThumbnailWidth, within / TileColumns * ThumbnailHeight,
            ThumbnailWidth, ThumbnailHeight);
    }
}

public sealed record TrickplayTile(string SheetUrl, int X, int Y, int Width, int Height);

/// <summary>Human names for subtitle/audio language tags.</summary>
public static class LanguageNames
{
    public static string Display(string? tag)
    {
        string? canonical = LanguageTags.Canonical(tag);
        if (canonical is null)
        {
            return "Unknown";
        }

        try
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo(canonical);
            string name = culture.EnglishName;
            return string.IsNullOrEmpty(name) || name.StartsWith("Unknown", StringComparison.Ordinal) ? canonical : name;
        }
        catch (System.Globalization.CultureNotFoundException)
        {
            return canonical;
        }
    }
}
