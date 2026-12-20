using Veyra.Core.Http;
using Veyra.Core.Models;

namespace Veyra.Core.Catalog;

/// <summary>Device-pixel artwork widths sent with every listing (cursors are bound to them).</summary>
public sealed record ArtworkWidths(int Poster, int Backdrop, int Still, int Logo, int Photo)
{
    /// <summary>Widths for a display at the given scale (1.0 = 96 DPI).</summary>
    public static ArtworkWidths ForScale(double scale)
    {
        double s = Math.Clamp(scale, 1, 4);
        return new ArtworkWidths(
            Poster: Round(220 * s),
            Backdrop: Round(1920 * Math.Min(s, 1.5)),
            Still: Round(420 * s),
            Logo: Round(480 * s),
            Photo: Round(160 * s));
    }

    internal Query Apply(Query query) => query
        .Add("poster_width", Poster)
        .Add("backdrop_width", Backdrop)
        .Add("still_width", Still)
        .Add("logo_width", Logo)
        .Add("photo_width", Photo);

    private static int Round(double v) => (int)Math.Clamp(Math.Round(v), 1, 7680);
}

/// <summary>Sort choices offered by library grids, as server field names.</summary>
public static class CatalogSorts
{
    public static readonly IReadOnlyList<(string Field, string Label, bool DefaultDescending)> All =
    [
        ("added_at", "Date added", true),
        ("title", "Title", false),
        ("release_date", "Release date", true),
        ("year", "Year", true),
        ("rating_imdb", "IMDb rating", true),
        ("runtime", "Runtime", true),
        ("date_viewed", "Last watched", true),
        ("random", "Random", false),
    ];
}

/// <summary>A grid query: what to page, how to filter and sort.</summary>
public sealed record CatalogQuery
{
    public string? LibraryId { get; init; }

    public string? Type { get; init; }

    public string? Genre { get; init; }

    public int? YearMin { get; init; }

    public int? YearMax { get; init; }

    public IReadOnlyList<string>? ContentRatings { get; init; }

    public string? SearchText { get; init; }

    public string? NamePrefix { get; init; }

    /// <summary>Sort field; null keeps the server's saved/default order.</summary>
    public string? SortField { get; init; }

    public bool SortDescending { get; init; }

    public string Source { get; init; } = "query";

    public string? CollectionId { get; init; }

    public string? PersonId { get; init; }

    public string? SectionId { get; init; }

    public string? Scope { get; init; }

    public int PageSize { get; init; } = 60;
}

/// <summary>Catalog reads and personal-state writes for the selected profile.</summary>
public sealed class CatalogService(SiloClient client)
{
    public SiloClient Client { get; } = client;

    public ArtworkWidths Widths { get; set; } = ArtworkWidths.ForScale(1);

    public async Task<IReadOnlyList<UserLibrary>> GetLibrariesAsync(CancellationToken cancellationToken = default)
    {
        UserLibraryCollection result = await Client.GetAsync<UserLibraryCollection>("/api/v2/user/libraries", AuthMode.Profile,
            cancellationToken).ConfigureAwait(false);
        return result.Items.OrderBy(l => l.SortOrder).ToList();
    }

    /// <summary>Home rows, with the featured row (hero) split out as the first featured section with items.</summary>
    public async Task<HomeScreen> GetHomeAsync(CancellationToken cancellationToken = default)
    {
        string path = Widths.Apply(new Query()).Apply("/api/v2/home/sections");
        SectionCollection result = await Client.GetAsync<SectionCollection>(path, AuthMode.Profile, cancellationToken)
            .ConfigureAwait(false);
        return HomeScreen.From(result.Sections);
    }

    public async Task<HomeScreen> GetLibraryHomeAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        string path = Widths.Apply(new Query()).Apply($"/api/v2/library/{Esc(libraryId)}/sections");
        SectionCollection result = await Client.GetAsync<SectionCollection>(path, AuthMode.Profile, cancellationToken)
            .ConfigureAwait(false);
        return HomeScreen.From(result.Sections);
    }

    /// <summary>One page of a grid. Pass the previous page's <c>next_cursor</c> to continue.</summary>
    public Task<CatalogBrowsePage> BrowseAsync(CatalogQuery query, string? cursor = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = new Query()
            .Add("source", query.Source == "query" ? null : query.Source)
            .Add("scope", query.Scope)
            .Add("section_id", query.SectionId)
            .Add("library_id", query.LibraryId)
            .Add("collection_id", query.CollectionId)
            .Add("person_id", query.PersonId)
            .Add("q", query.SearchText)
            .Add("name_prefix", query.NamePrefix)
            .Add("type", query.Type)
            .Add("genre", query.Genre)
            .Add("year_min", query.YearMin)
            .Add("year_max", query.YearMax)
            .AddEach("content_rating", query.ContentRatings)
            .Add("sort", query.SortField is null ? null : (query.SortDescending ? "-" : string.Empty) + query.SortField)
            .Add("limit", Math.Clamp(query.PageSize, 1, 200))
            .Add("cursor", cursor);
        return Client.GetAsync<CatalogBrowsePage>(Widths.Apply(q).Apply("/api/v2/catalog"), AuthMode.Profile, cancellationToken);
    }

    public Task<CatalogFilters> GetFiltersAsync(string? libraryId, CancellationToken cancellationToken = default) =>
        Client.GetAsync<CatalogFilters>(
            new Query().Add("library_id", libraryId).Add("skip_technical", true).Apply("/api/v2/catalog/filters"),
            AuthMode.Profile, cancellationToken);

    public Task<CatalogItemDetail> GetItemAsync(string contentId, string? libraryId = null, CancellationToken cancellationToken = default) =>
        Client.GetAsync<CatalogItemDetail>(
            Widths.Apply(new Query().Add("library_id", libraryId)).Apply($"/api/v2/catalog/items/{Esc(contentId)}"),
            AuthMode.Profile, cancellationToken);

    public async Task<IReadOnlyList<Season>> GetSeasonsAsync(string seriesId, string? libraryId = null,
        CancellationToken cancellationToken = default)
    {
        SeasonCollection result = await Client.GetAsync<SeasonCollection>(
            Widths.Apply(new Query().Add("library_id", libraryId)).Apply($"/api/v2/catalog/series/{Esc(seriesId)}/seasons"),
            AuthMode.Profile, cancellationToken).ConfigureAwait(false);
        return result.Items;
    }

    public async Task<IReadOnlyList<Episode>> GetEpisodesAsync(string seriesId, int seasonNumber, string? libraryId = null,
        CancellationToken cancellationToken = default)
    {
        EpisodeCollection result = await Client.GetAsync<EpisodeCollection>(
            Widths.Apply(new Query().Add("library_id", libraryId))
                .Apply($"/api/v2/catalog/series/{Esc(seriesId)}/seasons/{seasonNumber}/episodes"),
            AuthMode.Profile, cancellationToken).ConfigureAwait(false);
        return result.Items;
    }

    /// <summary>
    /// Season to open first: the server's play target, else the first regular season in progress,
    /// partly watched or unwatched; specials only if nothing else fits.
    /// </summary>
    public static Season? InitialSeason(IReadOnlyList<Season> seasons, int? playSeasonNumber)
    {
        ArgumentNullException.ThrowIfNull(seasons);
        if (seasons.Count == 0)
        {
            return null;
        }

        if (playSeasonNumber is { } target && seasons.FirstOrDefault(s => s.SeasonNumber == target) is { } match)
        {
            return match;
        }

        var regular = seasons.Where(s => s.SeasonNumber > 0 && s.IsSpecials != true).ToList();
        return regular.FirstOrDefault(s => s.UserData?.InProgressCount > 0)
               ?? regular.FirstOrDefault(s => s.UserData is { } d && d.WatchedCount > 0 && d.WatchedCount < s.EpisodeCount)
               ?? regular.FirstOrDefault(s => s.UserData?.Played != true)
               ?? regular.FirstOrDefault()
               ?? seasons[0];
    }

    public Task<Person> GetPersonAsync(string personId, CancellationToken cancellationToken = default) =>
        Client.GetAsync<Person>($"/api/v2/catalog/people/{Esc(personId)}", AuthMode.Profile, cancellationToken);

    public Task<CatalogBrowsePage> GetFilmographyAsync(string personId, string? cursor = null, CancellationToken cancellationToken = default) =>
        BrowseAsync(new CatalogQuery { Source = "person", PersonId = personId, SortField = "year", SortDescending = true, PageSize = 50 },
            cursor, cancellationToken);

    public Task<CatalogBrowsePage> SearchAsync(string text, string? type = null, string? cursor = null, int pageSize = 40,
        CancellationToken cancellationToken = default) =>
        BrowseAsync(new CatalogQuery { SearchText = text, Type = type, PageSize = pageSize }, cursor, cancellationToken);

    public async Task<IReadOnlyList<Person>> SearchPeopleAsync(string text, int limit = 12, CancellationToken cancellationToken = default)
    {
        PersonCollection result = await Client.GetAsync<PersonCollection>(
            new Query().Add("q", text).Add("limit", limit).Apply("/api/v2/catalog/people"), AuthMode.Profile, cancellationToken)
            .ConfigureAwait(false);
        return result.Items;
    }

    public async Task<IReadOnlyList<CatalogItem>> GetSimilarAsync(string contentId, int limit = 20, CancellationToken cancellationToken = default)
    {
        SimilarItems result = await Client.GetAsync<SimilarItems>(
            Widths.Apply(new Query().Add("limit", limit)).Apply($"/api/v2/recommendations/similar/{Esc(contentId)}"),
            AuthMode.Profile, cancellationToken).ConfigureAwait(false);
        return result.Items;
    }

    /// <summary>"For You": the server's personalised rows for this profile.</summary>
    public async Task<IReadOnlyList<RecommendationRow>> GetForYouAsync(CancellationToken cancellationToken = default)
    {
        RecommendationRowCollection result = await Client.GetAsync<RecommendationRowCollection>(
            Widths.Apply(new Query()).Apply("/api/v2/recommendations/discover"), AuthMode.Profile, cancellationToken).ConfigureAwait(false);
        return result.Items.Where(r => r.Items.Count > 0).ToList();
    }

    public Task<LibraryCollectionTab> GetLibraryCollectionsAsync(string libraryId, CancellationToken cancellationToken = default) =>
        Client.GetAsync<LibraryCollectionTab>($"/api/v2/library/{Esc(libraryId)}/collections", AuthMode.Profile, cancellationToken);

    /// <summary>One page of a server collection's titles.</summary>
    public Task<CatalogBrowsePage> GetCollectionItemsAsync(string collectionId, string? libraryId, string? cursor = null,
        bool personal = false, CancellationToken cancellationToken = default) =>
        BrowseAsync(new CatalogQuery
        {
            Source = personal ? "user_collection" : "library_collection",
            CollectionId = collectionId,
            LibraryId = libraryId,
            PageSize = 60,
        }, cursor, cancellationToken);

    public Task SetPlayedAsync(string contentId, bool played, CancellationToken cancellationToken = default) =>
        Write(played ? HttpMethod.Post : HttpMethod.Delete, $"/api/v2/watched/{Esc(contentId)}", null, cancellationToken);

    public Task SetFavoriteAsync(string contentId, bool favorite, CancellationToken cancellationToken = default) =>
        Write(favorite ? HttpMethod.Put : HttpMethod.Delete, $"/api/v2/favorites/{Esc(contentId)}", null, cancellationToken);

    public Task SetWatchlistAsync(string contentId, bool inWatchlist, CancellationToken cancellationToken = default) =>
        Write(inWatchlist ? HttpMethod.Put : HttpMethod.Delete, $"/api/v2/watchlist/{Esc(contentId)}", null, cancellationToken);

    /// <summary>Rates on the server's 1-10 scale (five stars with halves); null clears the rating.</summary>
    public Task SetRatingAsync(string contentId, int? rating, CancellationToken cancellationToken = default) =>
        rating is { } r
            ? Write(HttpMethod.Put, $"/api/v2/ratings/{Esc(contentId)}", new { rating = Math.Clamp(r, 1, 10) }, cancellationToken)
            : Write(HttpMethod.Delete, $"/api/v2/ratings/{Esc(contentId)}", null, cancellationToken);

    /// <summary>Removes a card from Continue Watching.</summary>
    public Task DismissFromContinueWatchingAsync(CatalogItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.ItemSource == "next_up" && item.SeriesId is { } seriesId
            ? Write(HttpMethod.Put, $"/api/v2/home/dismissals/next_up/{Esc(item.ContentId)}", new { series_id = seriesId }, cancellationToken)
            : Write(HttpMethod.Put, $"/api/v2/home/dismissals/continue_watching/{Esc(item.ContentId)}",
                new { progress_updated_at = item.ProgressUpdatedAt }, cancellationToken);
    }

    private Task Write(HttpMethod method, string path, object? body, CancellationToken cancellationToken) =>
        Client.SendAsync(method, path, body, AuthMode.Profile, singleAttempt: true, cancellationToken);

    private static string Esc(string id) => Uri.EscapeDataString(id);

    private sealed record SimilarItems(IReadOnlyList<CatalogItem> Items);
}

/// <summary>A home or library landing: one hero row plus the remaining rows with content.</summary>
public sealed record HomeScreen(Section? Hero, IReadOnlyList<Section> Rows)
{
    public static HomeScreen From(IReadOnlyList<Section> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        Section? hero = sections.FirstOrDefault(s => s.Featured && s.Items.Count > 0);
        return new HomeScreen(hero, sections.Where(s => s != hero && s.HasContent).ToList());
    }
}
