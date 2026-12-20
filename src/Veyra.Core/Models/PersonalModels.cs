namespace Veyra.Core.Models;

/// <summary>A page of catalog cards (favorites, watchlist).</summary>
public sealed record CatalogItemList
{
    public IReadOnlyList<CatalogItem> Items { get; init => field = value ?? []; } = [];

    public PageInfo? Page { get; init; }
}

public sealed record PersonalCollection(
    string Id,
    string Name,
    string? Description,
    string CreatorProfileId,
    bool IsShared,
    int ItemCount,
    string? PosterUrl,
    bool PosterIsCollage);

public sealed record PersonalCollectionCollection
{
    public IReadOnlyList<PersonalCollection> Items { get; init => field = value ?? []; } = [];
}

/// <summary>One airing on the release calendar.</summary>
public sealed record CalendarEvent(
    string ContentId,
    string Type,
    string Title,
    string AirDate,
    string LocalAirDate,
    string? AirTime,
    bool Watched,
    string? SeriesId,
    int? SeasonNumber,
    int? EpisodeNumber,
    string? EpisodeTitle,
    string? PosterUrl,
    IReadOnlyList<string>? Badges)
{
    /// <summary>The air instant (UTC), when the server knows the time as well as the day.</summary>
    public DateTimeOffset? AirAt { get; init; }
}

public sealed record CalendarDay
{
    public required string Date { get; init; }

    public IReadOnlyList<CalendarEvent> Items { get; init => field = value ?? []; } = [];
}

/// <summary><c>GET /api/v2/calendar</c>.</summary>
public sealed record Calendar
{
    public IReadOnlyList<CalendarDay> Events { get; init => field = value ?? []; } = [];
}

/// <summary>An inbox notification (e.g. a new episode of a followed series).</summary>
public sealed record NotificationItem(
    string Id,
    string Type,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt,
    string? SeriesId,
    string? SeriesTitle,
    string? EpisodeId,
    string? EpisodeTitle,
    int? SeasonNumber,
    int? EpisodeNumber,
    string? PosterUrl,
    string? LibraryId)
{
    public bool IsUnread => ReadAt is null;
}

public sealed record NotificationListOutputBody
{
    public IReadOnlyList<NotificationItem> Items { get; init => field = value ?? []; } = [];

    public PageInfo? Page { get; init; }

    public string? ReadCutoff { get; init; }
}

public sealed record NotificationCountOutputBody(int Count);

/// <summary><c>GET /api/v2/requests/status</c>.</summary>
public sealed record FeatureStatus(
    bool RequestsEnabled,
    string State,
    bool Allowed,
    bool FollowSupported,
    bool SeasonRequestsSupported,
    bool DiscoverRowsSupported)
{
    public bool IsAvailable => RequestsEnabled && Allowed && State == "available";
}

public sealed record RequestMediaState(
    bool Requestable,
    bool Following,
    bool RequestedByViewer,
    string? Reason,
    string? RequestId,
    string? State,
    string? Status);

/// <summary>A TMDB title shown in request discovery or search.</summary>
public sealed record RequestMediaResult(
    string MediaType,
    int TmdbId,
    string Title,
    string Availability,
    RequestMediaState? Request,
    bool InWatchlist,
    string? LibraryContentId,
    string? Overview,
    string? PosterPath,
    string? BackdropPath,
    int? Year,
    double? VoteAverage);

public sealed record RequestMediaPage
{
    public int Page { get; init; }

    public int TotalPages { get; init; }

    public IReadOnlyList<RequestMediaResult> Results { get; init => field = value ?? []; } = [];
}

public sealed record DiscoverSection
{
    public required string Key { get; init; }

    public required string Title { get; init; }

    public IReadOnlyList<RequestMediaResult> Results { get; init => field = value ?? []; } = [];
}

public sealed record DiscoverSectionCollection
{
    public IReadOnlyList<DiscoverSection> Items { get; init => field = value ?? []; } = [];
}

/// <summary>A request the viewer made.</summary>
public sealed record MediaRequest(
    string Id,
    string MediaType,
    int TmdbId,
    string Title,
    string Status,
    string Outcome,
    string? State,
    int? Year,
    string? PosterPath,
    string? PosterUrl,
    string? LibraryContentId,
    string? OutcomeReason,
    DateTimeOffset CreatedAt);

public sealed record MediaRequestCollection
{
    public IReadOnlyList<MediaRequest> Items { get; init => field = value ?? []; } = [];

    public PageInfo? Page { get; init; }
}

/// <summary>User-facing request state labels, as Silo's apps show them.</summary>
public static class RequestStates
{
    public static string Label(string? state, string? status, string? outcome) => (state ?? Fallback(status, outcome)) switch
    {
        "pending" => "Pending approval",
        "approved" => "Approved",
        "processing" => "Downloading",
        "partially_available" => "Partly available",
        "available" => "Available",
        "declined" => "Declined",
        "cancelled" => "Cancelled",
        "failed" => "Failed",
        _ => "Requested",
    };

    private static string? Fallback(string? status, string? outcome) => outcome switch
    {
        "declined" or "cancelled" or "failed" => outcome,
        _ => status switch
        {
            "queued" or "downloading" => "processing",
            "completed" => "available",
            _ => status,
        },
    };

    /// <summary>TMDB image URL for a request poster path, as Silo's clients build it.</summary>
    public static Uri? TmdbImage(string? path, string size = "w342") =>
        string.IsNullOrEmpty(path) ? null
        : path.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? new Uri(path)
        : new Uri($"https://image.tmdb.org/t/p/{size}{(path.StartsWith('/') ? path : "/" + path)}");
}

public sealed record HistoryWatch(string MediaItemId, DateTimeOffset WatchedAt, double DurationSeconds, bool Completed, string? Source);

/// <summary>A watch-history entry: the catalog card plus when and how it was watched.</summary>
public sealed record HistoryCard
{
    public required HistoryWatch Watch { get; init; }

    public required string ContentId { get; init; }

    public required string Type { get; init; }

    public required string Title { get; init; }

    public int? Year { get; init; }

    public string? SeriesId { get; init; }

    public string? SeriesTitle { get; init; }

    public int? SeasonNumber { get; init; }

    public int? EpisodeNumber { get; init; }

    public string? PosterUrl { get; init; }

    public string? BackdropUrl { get; init; }

    public string? SeriesBackdropUrl { get; init; }

    public bool IsEpisode => Type == "episode";
}

public sealed record HistoryCollection
{
    public IReadOnlyList<HistoryCard> Items { get; init => field = value ?? []; } = [];

    public PageInfo? Page { get; init; }
}
