namespace Veyra.Core.Models;

public sealed record PageInfo(bool HasMore, string? NextCursor);

public sealed record UserLibrary(string Id, string Name, string Type, int SortOrder, string? PosterUrl, bool BoxSetsEnabled)
{
    public LibraryKind Kind => LibraryKinds.Classify(Type);
}

public sealed record UserLibraryCollection(IReadOnlyList<UserLibrary> Items);

public enum LibraryKind
{
    Video,
    Audio,
    Reading,
    Other,
}

public static class LibraryKinds
{
    private static readonly HashSet<string> Video = ["movie", "movies", "series", "show", "shows", "tv", "video", "mixed"];
    private static readonly HashSet<string> Audio = ["music", "album", "albums", "artist", "artists", "audio", "audiobook", "audiobooks", "podcast", "podcasts"];
    private static readonly HashSet<string> Reading = ["ebook", "ebooks", "book", "books", "comic", "comics", "manga", "reading"];

    public static LibraryKind Classify(string? type)
    {
        string t = (type ?? string.Empty).Trim().ToLowerInvariant();
        return Video.Contains(t) ? LibraryKind.Video
            : Audio.Contains(t) ? LibraryKind.Audio
            : Reading.Contains(t) ? LibraryKind.Reading
            : LibraryKind.Other;
    }
}

public sealed record CatalogItemUserState(bool Played, bool IsFavorite, bool InWatchlist, bool NotInterested, int? WatchedCount, int? UnplayedCount);

public sealed record CatalogItemOverlay(
    string? Resolution,
    string? Hdr,
    string? Audio,
    string? AudioChannels,
    string? VideoCodec,
    string? Container,
    string? Edition,
    bool? MultiAudio,
    bool? MultiSub);

/// <summary>A card in any grid or row (<c>CatalogItem</c>).</summary>
public sealed record CatalogItem
{
    public required string ContentId { get; init; }

    public required string Type { get; init; }

    public required string Title { get; init; }

    public int? Year { get; init; }

    public string? Overview { get; init; }

    public IReadOnlyList<string>? Genres { get; init; }

    public string? ContentRating { get; init; }

    public int? Runtime { get; init; }

    public string? ReleaseDate { get; init; }

    public double? RatingImdb { get; init; }

    public double? RatingTmdb { get; init; }

    public string? SeriesId { get; init; }

    public string? SeriesTitle { get; init; }

    public int? SeasonNumber { get; init; }

    public int? EpisodeNumber { get; init; }

    public string? PosterUrl { get; init; }

    public string? PosterThumbhash { get; init; }

    public string? BackdropUrl { get; init; }

    public string? BackdropThumbhash { get; init; }

    public string? LogoUrl { get; init; }

    public string? SeriesPosterUrl { get; init; }

    public string? SeriesBackdropUrl { get; init; }

    public string? SeasonPosterUrl { get; init; }

    public bool? PosterIsEpisodeStill { get; init; }

    public CatalogItemUserState? UserState { get; init; }

    public double? PositionSeconds { get; init; }

    public double? DurationSeconds { get; init; }

    public DateTimeOffset? ProgressUpdatedAt { get; init; }

    public string? ItemSource { get; init; }

    public string? PlayContentId { get; init; }

    public IReadOnlyList<string>? Badges { get; init; }

    public CatalogItemOverlay? OverlaySummary { get; init; }

    public bool IsEpisode => Type == "episode";

    public bool IsSeries => Type == "series";

    public bool IsSeason => Type == "season";

    /// <summary>Played fraction 0..1 for an in-progress item, else null.</summary>
    public double? Progress =>
        PositionSeconds is > 0 && DurationSeconds is > 0
            ? Math.Clamp(PositionSeconds.Value / DurationSeconds.Value, 0, 1)
            : null;

    /// <summary>"S1 · E3" for episodes.</summary>
    public string? EpisodeLabel =>
        IsEpisode && SeasonNumber is { } s && EpisodeNumber is { } e ? $"S{s} · E{e}" : null;
}

public sealed record Section
{
    public required string Id { get; init; }

    public required string SectionType { get; init; }

    public required string Title { get; init; }

    public bool Featured { get; init; }

    public int TotalCount { get; init; }

    public string? LibraryId { get; init; }

    public IReadOnlyList<CatalogItem> Items { get; init => field = value ?? []; } = [];

    public IReadOnlyList<SectionCollectionCard>? Collections { get; init; }

    public bool HasContent => Items.Count > 0 || Collections is { Count: > 0 };

    public bool HasMore => TotalCount > Items.Count;
}

public sealed record SectionCollection(IReadOnlyList<Section> Sections);

public sealed record SectionCollectionCard(
    string Id,
    string Source,
    string Title,
    string? PosterUrl,
    bool PosterIsCollage,
    int ItemCount,
    string? LibraryId);

public sealed record EffectiveSort(string Field, string Order);

public sealed record CatalogBrowsePage(
    IReadOnlyList<CatalogItem> Items,
    PageInfo? Page,
    int Total,
    bool TotalExact,
    string? WindowCursor,
    EffectiveSort? EffectiveSort);

public sealed record CatalogFilters(
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> ContentRatings,
    IReadOnlyList<string> Studios);

public sealed record CatalogRating(string Source, string Name, double Score, string Display);

public sealed record CastCredit(string Name, string? Character, int Order, string? PersonId, string? PhotoUrl);

public sealed record CrewCredit(string Name, string Job, string? PersonId, string? PhotoUrl);

public sealed record Marker(double Start, double End);

public sealed record VersionChapter(int Index, string? Title, double StartSeconds, double EndSeconds, string? ThumbnailUrl);

public sealed record VideoTrack(
    string? Codec,
    string? Profile,
    int? Width,
    int? Height,
    string? FrameRate,
    int? BitDepth,
    string? VideoRange,
    string? VideoRangeType,
    string? DolbyVision,
    string? Title);

public sealed record AudioTrack(
    string? Codec,
    string? Profile,
    int? Channels,
    string? Layout,
    string? Language,
    string? Title,
    bool Default);

public sealed record VersionSubtitleTrack(
    int? Index,
    string? Codec,
    string? Language,
    string? Title,
    bool Forced,
    bool Default,
    bool External,
    bool HearingImpaired);

public sealed record FileVersion
{
    public required string FileId { get; init; }

    public string? FileName { get; init; }

    public string? Resolution { get; init; }

    public string? CodecVideo { get; init; }

    public string? CodecAudio { get; init; }

    public bool Hdr { get; init; }

    public string? Container { get; init; }

    public long FileSize { get; init; }

    public long Duration { get; init; }

    public long Bitrate { get; init; }

    public string? EditionRaw { get; init; }

    public Marker? Intro { get; init; }

    public Marker? Credits { get; init; }

    public Marker? Recap { get; init; }

    public IReadOnlyList<VersionChapter>? Chapters { get; init; }

    public IReadOnlyList<VideoTrack>? VideoTracks { get; init; }

    public IReadOnlyList<AudioTrack>? AudioTracks { get; init; }

    public IReadOnlyList<VersionSubtitleTrack>? SubtitleTracks { get; init; }

    /// <summary>"2160p · HEVC · HDR · TrueHD 7.1" style summary for version pickers.</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(EditionRaw))
            {
                parts.Add(EditionRaw);
            }

            if (!string.IsNullOrEmpty(Resolution))
            {
                parts.Add(Resolution);
            }

            if (!string.IsNullOrEmpty(CodecVideo))
            {
                parts.Add(CodecVideo.ToUpperInvariant());
            }

            VideoTrack? video = VideoTracks is { Count: > 0 } tracks ? tracks[0] : null;
            if (!string.IsNullOrEmpty(video?.DolbyVision))
            {
                parts.Add("Dolby Vision");
            }
            else if (Hdr)
            {
                parts.Add(string.IsNullOrEmpty(video?.VideoRangeType) ? "HDR" : video.VideoRangeType.ToUpperInvariant());
            }

            if (!string.IsNullOrEmpty(CodecAudio))
            {
                parts.Add(CodecAudio.ToUpperInvariant());
            }

            return string.Join(" · ", parts);
        }
    }
}

public sealed record WatchRollup(
    bool Played,
    int WatchedCount,
    int UnplayedCount,
    int InProgressCount,
    bool? IsInProgress,
    double? PositionSeconds,
    double? DurationSeconds);

public sealed record ItemExtra(string ContentId, string Kind, string Title, double? DurationSeconds, string? StillUrl);

/// <summary><c>GET /api/v2/catalog/items/{id}</c>.</summary>
public sealed record CatalogItemDetail
{
    public required string ContentId { get; init; }

    public required string Type { get; init; }

    public required string Title { get; init; }

    public string? OriginalTitle { get; init; }

    public int? Year { get; init; }

    public string? Tagline { get; init; }

    public string? Overview { get; init; }

    public int? Runtime { get; init; }

    public string? ContentRating { get; init; }

    public IReadOnlyList<string> Genres { get; init => field = value ?? []; } = [];

    public IReadOnlyList<string>? Studios { get; init; }

    public IReadOnlyList<string>? Networks { get; init; }

    public string? ReleaseDate { get; init; }

    public string? FirstAirDate { get; init; }

    public string? ShowStatus { get; init; }

    public IReadOnlyList<CatalogRating> Ratings { get; init => field = value ?? []; } = [];

    public string? PosterUrl { get; init; }

    public string? BackdropUrl { get; init; }

    public string? LogoUrl { get; init; }

    public string? SeriesId { get; init; }

    public string? SeriesTitle { get; init; }

    public int? SeasonNumber { get; init; }

    public int? EpisodeNumber { get; init; }

    public int? SeasonCount { get; init; }

    public int? EpisodeCount { get; init; }

    public IReadOnlyList<CastCredit> Cast { get; init => field = value ?? []; } = [];

    public IReadOnlyList<CrewCredit> Crew { get; init => field = value ?? []; } = [];

    public IReadOnlyList<FileVersion> Versions { get; init => field = value ?? []; } = [];

    public CatalogItemUserState? UserState { get; init; }

    public WatchRollup? UserData { get; init; }

    public double? PositionSeconds { get; init; }

    public double? DurationSeconds { get; init; }

    public int? UserRating { get; init; }

    public string? PlayContentId { get; init; }

    public int? PlaySeasonNumber { get; init; }

    public IReadOnlyList<ItemExtra>? Extras { get; init; }

    public CatalogItemOverlay? OverlaySummary { get; init; }

    public bool IsSeries => Type == "series";

    public bool IsSeason => Type == "season";

    public bool IsEpisode => Type == "episode";

    public bool IsPlayableLeaf => Type is "movie" or "episode";

    public IEnumerable<CrewCredit> Directors => Crew.Where(c => c.Job == "Director");

    public IEnumerable<CrewCredit> Writers => Crew.Where(c => c.Job is "Writer" or "Screenplay");
}

public sealed record Season(
    string ContentId,
    int SeasonNumber,
    bool? IsSpecials,
    string Title,
    string? Overview,
    string? AirDate,
    int EpisodeCount,
    string? PosterUrl,
    string? PlayContentId,
    WatchRollup? UserData);

public sealed record SeasonCollection(IReadOnlyList<Season> Items);

public sealed record EpisodeFile(string FileId, string? Resolution, string? CodecVideo, bool? Hdr, int? AudioChannels);

public sealed record Episode(
    string ContentId,
    int SeasonNumber,
    int EpisodeNumber,
    int? EpisodeNumberEnd,
    string Title,
    string? Overview,
    string? AirDate,
    int Runtime,
    string? StillUrl,
    string? StillThumbhash,
    bool? StillIsEpisodeStill,
    WatchRollup? UserData,
    IReadOnlyList<EpisodeFile>? Files)
{
    public double? Progress =>
        UserData is { PositionSeconds: > 0 } d && Runtime > 0
            ? Math.Clamp(d.PositionSeconds!.Value / (Runtime * 60.0), 0, 1)
            : null;

    public bool IsWatched => UserData?.Played == true;

    public string NumberLabel => EpisodeNumberEnd is { } end && end > EpisodeNumber
        ? $"E{EpisodeNumber}–{end}"
        : $"E{EpisodeNumber}";
}

public sealed record EpisodeCollection(IReadOnlyList<Episode> Items);

public sealed record Person(
    string Id,
    string Name,
    string? Bio,
    string? BirthDate,
    string? DeathDate,
    string? Birthplace,
    string? PhotoUrl);

public sealed record PersonCollection(IReadOnlyList<Person> Items);

/// <summary>A personalised row of "For You" (<c>GET /api/v2/recommendations/discover</c>).</summary>
public sealed record RecommendationRow
{
    public required string Type { get; init; }

    public required string Title { get; init; }

    public string? Key { get; init; }

    public string? Kind { get; init; }

    public IReadOnlyList<CatalogItem> Items { get; init => field = value ?? []; } = [];
}

public sealed record RecommendationRowCollection
{
    public IReadOnlyList<RecommendationRow> Items { get; init => field = value ?? []; } = [];
}

/// <summary>A collection tile on a library's Collections tab.</summary>
public sealed record LibraryCollectionCard(
    string Id,
    string Title,
    string? PosterUrl,
    bool PosterIsCollage,
    int ItemCount,
    bool? Featured,
    string? CreatorProfileId);

public sealed record LibraryCollectionGroup
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public int SortOrder { get; init; }

    public IReadOnlyList<LibraryCollectionCard> Collections { get; init => field = value ?? []; } = [];
}

public sealed record LibraryCollectionUngrouped
{
    public int SortOrder { get; init; }

    public IReadOnlyList<LibraryCollectionCard> Collections { get; init => field = value ?? []; } = [];
}

/// <summary>The parts of a full curated collection that the tab's cards don't carry.</summary>
public sealed record CuratedCollectionStamp(string Id, DateTimeOffset? CreatedAt);

/// <summary><c>GET /api/v2/library/{id}/collections</c>.</summary>
public sealed record LibraryCollectionTab
{
    public required string LibraryId { get; init; }

    public IReadOnlyList<LibraryCollectionGroup> Groups { get; init => field = value ?? []; } = [];

    public LibraryCollectionUngrouped? Ungrouped { get; init; }

    /// <summary>Every visible curated collection in full; Veyra reads only what the cards lack (when each was added).</summary>
    public IReadOnlyList<CuratedCollectionStamp> Collections { get; init => field = value ?? []; } = [];

    /// <summary>Groups in display order, with the ungrouped collections at their sort position.</summary>
    public IReadOnlyList<(string? Name, IReadOnlyList<LibraryCollectionCard> Cards)> Ordered()
    {
        var list = Groups.Select(g => (g.SortOrder, (string?)g.Name, g.Collections)).ToList();
        if (Ungrouped is { Collections.Count: > 0 } u)
        {
            list.Add((u.SortOrder, null, u.Collections));
        }

        return list.Where(g => g.Collections.Count > 0).OrderBy(g => g.SortOrder)
            .Select(g => (g.Item2, g.Collections)).ToList();
    }
}
