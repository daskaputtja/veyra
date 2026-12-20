using Veyra.Core.Http;
using Veyra.Core.Models;

namespace Veyra.Core.Catalog;

/// <summary>The profile's own things: favourites, watchlist, collections, calendar, inbox and requests.</summary>
public sealed class PersonalService(SiloClient client, Func<ArtworkWidths> widths)
{
    public SiloClient Client { get; } = client;

    public Task<CatalogItemList> GetFavoritesAsync(string? cursor = null, CancellationToken cancellationToken = default) =>
        Client.GetAsync<CatalogItemList>(widths().Apply(new Query().Add("limit", 60).Add("cursor", cursor)).Apply("/api/v2/favorites"),
            AuthMode.Profile, cancellationToken);

    public Task<CatalogItemList> GetWatchlistAsync(string? cursor = null, CancellationToken cancellationToken = default) =>
        Client.GetAsync<CatalogItemList>(widths().Apply(new Query().Add("limit", 60).Add("cursor", cursor)).Apply("/api/v2/watchlist"),
            AuthMode.Profile, cancellationToken);

    public Task<HistoryCollection> GetHistoryAsync(string? cursor = null, CancellationToken cancellationToken = default) =>
        Client.GetAsync<HistoryCollection>(widths().Apply(new Query().Add("limit", 100).Add("cursor", cursor)).Apply("/api/v2/history"),
            AuthMode.Profile, cancellationToken);

    /// <summary>Asks the server to re-fetch an item's metadata (administrators and metadata curators only).</summary>
    public Task RefreshMetadataAsync(string contentId, string? libraryId, CancellationToken cancellationToken = default) =>
        Client.SendAsync(HttpMethod.Post, $"/api/v2/admin/items/{Uri.EscapeDataString(contentId)}/refresh-metadata",
            new { mode = "quick", library_id = libraryId }, AuthMode.Profile, singleAttempt: true, cancellationToken);

    public async Task<IReadOnlyList<PersonalCollection>> GetCollectionsAsync(CancellationToken cancellationToken = default) =>
        (await Client.GetAsync<PersonalCollectionCollection>("/api/v2/collections", AuthMode.Profile, cancellationToken)
            .ConfigureAwait(false)).Items;

    /// <summary>Releases between two dates. <paramref name="filter"/>: all, following, favorites, watchlist.</summary>
    public Task<Calendar> GetCalendarAsync(DateOnly start, DateOnly end, string filter = "all", string? timeZone = null,
        string? libraryId = null, CancellationToken cancellationToken = default) =>
        Client.GetAsync<Calendar>(new Query()
            .Add("start", start.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))
            .Add("end", end.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))
            .Add("filter", filter)
            .Add("timezone", timeZone)
            .Add("library_id", libraryId)
            .Apply("/api/v2/calendar"), AuthMode.Profile, cancellationToken);

    public Task<NotificationListOutputBody> GetNotificationsAsync(string? cursor = null, CancellationToken cancellationToken = default) =>
        Client.GetAsync<NotificationListOutputBody>(new Query().Add("limit", 50).Add("cursor", cursor).Apply("/api/v2/notifications"),
            AuthMode.Profile, cancellationToken);

    public async Task<int> GetUnreadNotificationCountAsync(CancellationToken cancellationToken = default) =>
        (await Client.GetAsync<NotificationCountOutputBody>("/api/v2/notifications/unread-count", AuthMode.Profile, cancellationToken)
            .ConfigureAwait(false)).Count;

    public Task MarkNotificationReadAsync(string id, CancellationToken cancellationToken = default) =>
        Client.SendAsync(HttpMethod.Post, $"/api/v2/notifications/{Uri.EscapeDataString(id)}/read", null, AuthMode.Profile, singleAttempt: true,
            cancellationToken);

    /// <summary>Marks everything up to <paramref name="through"/> (the list's read cutoff) as read.</summary>
    public Task MarkAllNotificationsReadAsync(string through, CancellationToken cancellationToken = default) =>
        Client.SendAsync(HttpMethod.Post, "/api/v2/notifications/read-all", new { through }, AuthMode.Profile, singleAttempt: true,
            cancellationToken);

    public Task<FeatureStatus> GetRequestStatusAsync(CancellationToken cancellationToken = default) =>
        Client.GetAsync<FeatureStatus>("/api/v2/requests/status", AuthMode.Profile, cancellationToken);

    public async Task<IReadOnlyList<DiscoverSection>> GetRequestDiscoverAsync(CancellationToken cancellationToken = default) =>
        (await Client.GetAsync<DiscoverSectionCollection>("/api/v2/requests/discover", AuthMode.Profile, cancellationToken)
            .ConfigureAwait(false)).Items.Where(s => s.Results.Count > 0).ToList();

    public Task<RequestMediaPage> SearchRequestableAsync(string text, int page = 1, CancellationToken cancellationToken = default) =>
        Client.GetAsync<RequestMediaPage>(new Query().Add("q", text).Add("page", page).Apply("/api/v2/requests/search"),
            AuthMode.Profile, cancellationToken);

    public Task<MediaRequestCollection> GetMyRequestsAsync(string? cursor = null, CancellationToken cancellationToken = default) =>
        Client.GetAsync<MediaRequestCollection>(new Query().Add("limit", 50).Add("cursor", cursor).Apply("/api/v2/requests/mine"),
            AuthMode.Profile, cancellationToken);

    /// <summary>Requests a film or a whole series (every season).</summary>
    public Task<MediaRequest> CreateRequestAsync(RequestMediaResult title, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(title);
        return Client.SendAsync<MediaRequest>(HttpMethod.Post, "/api/v2/requests", new
        {
            media_type = title.MediaType,
            tmdb_id = title.TmdbId,
            title = title.Title,
            year = title.Year,
            overview = title.Overview,
            poster_path = title.PosterPath,
            backdrop_path = title.BackdropPath,
        }, AuthMode.Profile, singleAttempt: true, cancellationToken);
    }

    public Task<MediaRequest> CancelRequestAsync(string requestId, CancellationToken cancellationToken = default) =>
        Client.SendAsync<MediaRequest>(HttpMethod.Post, $"/api/v2/requests/{Uri.EscapeDataString(requestId)}/cancel", new { },
            AuthMode.Profile, singleAttempt: true, cancellationToken);

    /// <summary>Get told when someone else's request becomes available.</summary>
    public Task FollowAsync(RequestMediaResult title, bool follow, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(title);
        string path = $"/api/v2/requests/follows/{Uri.EscapeDataString(title.MediaType)}/{title.TmdbId}";
        return Client.SendAsync(follow ? HttpMethod.Put : HttpMethod.Delete, path, null, AuthMode.Profile, singleAttempt: true, cancellationToken);
    }
}
