using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Veyra.Core.Catalog;
using Veyra.Core.Http;
using Veyra.Core.Models;
using Veyra.Core.Playback;
using Veyra.Presentation.Services;

namespace Veyra.Presentation.ViewModels;

/// <summary>Sidebar entry for a library.</summary>
public sealed class LibraryNavItem(UserLibrary library)
{
    public UserLibrary Library { get; } = library;

    public string Id => Library.Id;

    public string Name => Library.Name;

    /// <summary>Segoe Fluent Icons glyph for the library type.</summary>
    public string Glyph => Library.Type.ToLowerInvariant() switch
    {
        "movies" or "movie" => "\uE8B2",
        "series" or "shows" or "tv" => "\uE7F4",
        "music" => "\uE8D6",
        "audiobooks" or "podcasts" => "\uE8D6",
        "ebooks" or "books" or "manga" => "\uE736",
        _ => "\uE8B7",
    };
}

/// <summary>The signed-in window: sidebar libraries, profile and account actions.</summary>
public sealed partial class ShellViewModel(AppSession session, INavigator navigator) : ViewModelBase
{
    public ObservableCollection<LibraryNavItem> Libraries { get; } = [];

    public string ProfileName => session.Profile?.Name ?? string.Empty;

    public string ProfileInitial => session.Profile?.Initial ?? "?";

    public Uri? ProfileAvatar => session.Image(session.Profile?.AvatarUrl);

    public string ServerName => session.Server?.Name ?? string.Empty;

    public string AccountName => session.Account?.Username ?? string.Empty;

    public bool IsAdmin => session.Account?.IsAdmin == true;

    [ObservableProperty]
    public partial int UnreadNotifications { get; set; }

    public bool HasUnread => UnreadNotifications > 0;

    partial void OnUnreadNotificationsChanged(int value) => OnPropertyChanged(nameof(HasUnread));

    [ObservableProperty]
    public partial bool RequestsAvailable { get; set; }

    /// <summary>Refreshes the inbox badge and whether the server offers requests.</summary>
    public async Task RefreshStatusAsync()
    {
        try
        {
            UnreadNotifications = Math.Min(99, await session.Personal.GetUnreadNotificationCountAsync());
        }
        catch (Veyra.Core.Http.SiloApiException)
        {
            UnreadNotifications = 0;
        }

        try
        {
            RequestsAvailable = (await session.Personal.GetRequestStatusAsync()).IsAvailable;
        }
        catch (Veyra.Core.Http.SiloApiException)
        {
            RequestsAvailable = false;
        }
    }

    public Uri? WebAdminUri => session.HasServer ? new Uri(session.Client.BaseUri, "admin") : null;

    public void Load()
    {
        Libraries.Clear();
        foreach (UserLibrary library in session.Libraries.Where(l => l.Kind == LibraryKind.Video))
        {
            Libraries.Add(new LibraryNavItem(library));
        }

        OnPropertyChanged(string.Empty);
    }

    [RelayCommand]
    private void SwitchProfile()
    {
        session.LeaveProfile();
        navigator.ShowOnboarding();
    }

    [RelayCommand]
    private async Task SignOutAsync()
    {
        await RunAsync(() => session.SignOutAsync());
        navigator.ShowOnboarding();
    }
}

/// <summary>Home, or a library's landing: a hero carousel plus server-defined rows.</summary>
public sealed partial class HomeViewModel(AppSession session, INavigator navigator) : ViewModelBase
{
    private string? _libraryId;
    private long _loadedVersion = -1;
    private Task? _quietRefresh;
    private bool _quietAgain;

    public ObservableCollection<MediaCard> Hero { get; } = [];

    public ObservableCollection<MediaRow> Rows { get; } = [];

    [ObservableProperty]
    public partial MediaCard? Featured { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    /// <summary>The server reported a change since the rows were last read.</summary>
    public bool IsStale => _loadedVersion != session.Live.HomeVersion;

    public Task LoadAsync(string? libraryId = null)
    {
        _libraryId = libraryId;
        return RefreshAsync();
    }

    /// <summary>
    /// Re-reads Home without the busy ring or an error banner, keeping what's on screen when it fails, and changes only
    /// the rows that differ, so a live update doesn't flash the page. Calls while one runs fold into one more read.
    /// </summary>
    public Task RefreshQuietlyAsync()
    {
        if (_quietRefresh is { IsCompleted: false })
        {
            _quietAgain = true;
            return _quietRefresh;
        }

        _quietRefresh = QuietLoopAsync();
        return _quietRefresh;
    }

    private async Task QuietLoopAsync()
    {
        do
        {
            _quietAgain = false;
            long version = session.Live.HomeVersion;
            try
            {
                Apply(await ReadAsync().ConfigureAwait(true), version);
            }
            catch (Exception ex) when (ex is SiloApiException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                // Keep the rows on screen; the next change or visit tries again.
            }
        }
        while (_quietAgain);
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        long version = session.Live.HomeVersion;
        HomeScreen? screen = null;
        if (await RunAsync(async () => screen = await ReadAsync()))
        {
            Apply(screen!, version);
        }
    }

    private Task<HomeScreen> ReadAsync() => _libraryId is null
        ? session.Catalog.GetHomeAsync()
        : session.Catalog.GetLibraryHomeAsync(_libraryId);

    private void Apply(HomeScreen screen, long version)
    {
        _loadedVersion = version;
        IEnumerable<CatalogItem> heroItems = screen.Hero?.Items
            ?? screen.Rows.FirstOrDefault(r => r.SectionType.StartsWith("recently_added", StringComparison.Ordinal))?.Items
            ?? [];
        List<MediaCard> hero = heroItems.Take(8).Select(item => new MediaCard(item, session, landscape: true)).ToList();
        if (!hero.Select(c => c.Signature).SequenceEqual(Hero.Select(c => c.Signature)))
        {
            string? featuredId = Featured?.ContentId;
            Hero.Clear();
            foreach (MediaCard card in hero)
            {
                Hero.Add(card);
            }

            // Stay on the title being shown when it is still featured.
            Featured = Hero.FirstOrDefault(c => c.ContentId == featuredId) ?? Hero.FirstOrDefault();
        }

        Reconcile.ById(Rows, screen.Rows.Select(section => MediaRow.From(section, session)).ToList(), r => r.Id, r => r.Signature);
        IsEmpty = Rows.Count == 0 && Hero.Count == 0;
    }

    [RelayCommand]
    private void Open(MediaCard? card)
    {
        if (card is not null)
        {
            navigator.Navigate(new DetailRoute(card.ContentId, _libraryId));
        }
    }

    /// <summary>Opens the title a Continue Watching card belongs to (the series, for an episode).</summary>
    [RelayCommand]
    private void OpenTitle(MediaCard? card)
    {
        if (card is not null)
        {
            navigator.Navigate(new DetailRoute(card.TitleId, _libraryId));
        }
    }

    [RelayCommand]
    private void Play(MediaCard? card)
    {
        if (card is not null)
        {
            navigator.Navigate(new PlayerRoute(new Core.Playback.PlayRequest(card.Item.PlayContentId ?? card.ContentId)));
        }
    }

    [RelayCommand]
    private async Task MarkPlayedAsync(MediaCard? card)
    {
        if (card is not null && await RunAsync(() => session.Catalog.SetPlayedAsync(card.ContentId, !card.IsPlayed)))
        {
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private async Task RemoveFromContinueWatchingAsync(MediaCard? card)
    {
        if (card is not null && await RunAsync(() => session.Catalog.DismissFromContinueWatchingAsync(card.Item)))
        {
            await RefreshAsync();
        }
    }
}

/// <summary>A sort option offered by library grids.</summary>
public sealed record SortOption(string Field, string Label, bool DefaultDescending);

public sealed record CollectionSortOption(CollectionSortMode Mode, string Label);

/// <summary>A library grid with infinite scrolling, sort, genre and A-Z filters.</summary>
public sealed partial class LibraryViewModel(AppSession session, INavigator navigator) : ViewModelBase
{
    private string? _cursor;
    private bool _hasMore;
    private int _generation;

    public ObservableCollection<MediaCard> Items { get; } = [];

    /// <summary>The library's server-defined rows (the "Recommended" tab).</summary>
    public ObservableCollection<MediaRow> RecommendedRows { get; } = [];

    public ObservableCollection<CollectionGroup> CollectionGroups { get; } = [];

    /// <summary><c>recommended</c>, <c>library</c> or <c>collections</c>.</summary>
    [ObservableProperty]
    public partial string Tab { get; set; } = "recommended";

    public bool IsRecommendedTab => Tab == "recommended";

    public bool IsLibraryTab => Tab == "library";

    public bool IsCollectionsTab => Tab == "collections";

    [ObservableProperty]
    public partial bool HasNoCollections { get; set; }

    [ObservableProperty]
    public partial bool HasNoRecommendations { get; set; }

    private bool _recommendedLoaded;
    private bool _collectionsLoaded;
    private bool _gridLoaded;

    partial void OnTabChanged(string value)
    {
        OnPropertyChanged(nameof(IsRecommendedTab));
        OnPropertyChanged(nameof(IsLibraryTab));
        OnPropertyChanged(nameof(IsCollectionsTab));
        _ = LoadTabAsync();
    }

    private async Task LoadTabAsync()
    {
        if (Library is null)
        {
            return;
        }

        switch (Tab)
        {
            case "recommended" when !_recommendedLoaded:
                _recommendedLoaded = true;
                await RunAsync(async () =>
                {
                    Veyra.Core.Catalog.HomeScreen screen = await session.Catalog.GetLibraryHomeAsync(Library.Id);
                    RecommendedRows.Clear();
                    foreach (Section section in (screen.Hero is { } hero ? screen.Rows.Prepend(hero) : screen.Rows))
                    {
                        RecommendedRows.Add(MediaRow.From(section, session));
                    }

                    HasNoRecommendations = RecommendedRows.Count == 0;
                });
                if (HasNoRecommendations)
                {
                    Tab = "library";
                }

                break;
            case "collections" when !_collectionsLoaded:
                _collectionsLoaded = true;
                await RunAsync(async () =>
                {
                    _collectionsTab = await session.Catalog.GetLibraryCollectionsAsync(Library.Id);
                    ShowCollections();
                });
                break;
            case "library" when !_gridLoaded:
                _gridLoaded = true;
                await ReloadAsync();
                break;
        }
    }

    private LibraryCollectionTab? _collectionsTab;

    public IReadOnlyList<CollectionSortOption> CollectionSortOptions { get; } =
        CollectionSort.Options.Select(o => new CollectionSortOption(o.Mode, o.Label)).ToList();

    [ObservableProperty]
    public partial CollectionSortOption? CollectionSortChoice { get; set; }

    partial void OnCollectionSortChoiceChanged(CollectionSortOption? value)
    {
        if (value is null)
        {
            return;
        }

        if (session.Preferences.CollectionSort != value.Mode.ToString())
        {
            session.SavePreferences(session.Preferences with { CollectionSort = value.Mode.ToString() });
        }

        ShowCollections();
    }

    /// <summary>Rebuilds the Collections tab from the loaded response in the chosen order, within each admin group.</summary>
    private void ShowCollections()
    {
        if (_collectionsTab is not { } tab || Library is null)
        {
            return;
        }

        CollectionSortMode mode = CollectionSortChoice?.Mode ?? CollectionSortMode.Server;
        Dictionary<string, DateTimeOffset> addedAt = tab.Collections
            .Where(c => c.CreatedAt is not null)
            .GroupBy(c => c.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().CreatedAt!.Value, StringComparer.Ordinal);

        CollectionGroups.Clear();
        foreach ((string? name, IReadOnlyList<LibraryCollectionCard> cards) in tab.Ordered())
        {
            IReadOnlyList<LibraryCollectionCard> sorted = CollectionSort.Apply(cards, mode, addedAt);
            CollectionGroups.Add(new CollectionGroup(name, sorted.Select(c => new CollectionCard(c, Library.Id, session)).ToList()));
        }

        HasNoCollections = CollectionGroups.Count == 0;
    }

    [RelayCommand]
    private void OpenCollection(CollectionCard? card)
    {
        if (card is not null)
        {
            navigator.Navigate(new CollectionRoute(card.Id, card.LibraryId, card.Title, card.IsPersonal));
        }
    }

    public IReadOnlyList<SortOption> SortOptions { get; } =
        CatalogSorts.All.Select(s => new SortOption(s.Field, s.Label, s.DefaultDescending)).ToList();

    public ObservableCollection<string> Genres { get; } = [];

    public IReadOnlyList<string> Letters { get; } = ["All", "#", .. Enumerable.Range('A', 26).Select(c => ((char)c).ToString())];

    [ObservableProperty]
    public partial UserLibrary? Library { get; set; }

    [ObservableProperty]
    public partial SortOption? Sort { get; set; }

    [ObservableProperty]
    public partial bool SortDescending { get; set; } = true;

    [ObservableProperty]
    public partial string? Genre { get; set; }

    [ObservableProperty]
    public partial string Letter { get; set; } = "All";

    [ObservableProperty]
    public partial int Total { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingMore { get; set; }

    public string Title => Library?.Name ?? string.Empty;

    public string CountLabel => Total == 1 ? "1 title" : $"{Total:N0} titles";

    partial void OnTotalChanged(int value) => OnPropertyChanged(nameof(CountLabel));

    partial void OnLibraryChanged(UserLibrary? value) => OnPropertyChanged(nameof(Title));

    public async Task LoadAsync(string libraryId)
    {
        Library = session.Libraries.FirstOrDefault(l => l.Id == libraryId);
        _recommendedLoaded = _collectionsLoaded = _gridLoaded = false;
        _sortReady = false;
        _collectionsTab = null;
        CollectionSortMode savedCollectionSort = CollectionSort.Parse(session.Preferences.CollectionSort);
        CollectionSortChoice ??= CollectionSortOptions.First(o => o.Mode == savedCollectionSort);
        Sort ??= SortOptions[0];
        _sortReady = true;
        Genres.Clear();
        try
        {
            CatalogFilters filters = await session.Catalog.GetFiltersAsync(libraryId);
            Genres.Add("All genres");
            foreach (string g in filters.Genres)
            {
                Genres.Add(g);
            }
        }
        catch (SiloApiException)
        {
            // Filters are optional; the grid still works.
        }

        await LoadTabAsync();
    }

    private bool _sortReady;

    partial void OnSortChanged(SortOption? value)
    {
        if (value is not null)
        {
            SortDescending = value.DefaultDescending;
        }

        _ = ReloadAsync();
    }

    partial void OnSortDescendingChanged(bool value) => _ = ReloadAsync();

    partial void OnGenreChanged(string? value) => _ = ReloadAsync();

    partial void OnLetterChanged(string value) => _ = ReloadAsync();

    [RelayCommand]
    private void ToggleSortDirection() => SortDescending = !SortDescending;

    [RelayCommand]
    private void SelectLetter(string? letter) => Letter = letter ?? "All";

    public async Task ReloadAsync()
    {
        if (Library is null || !_sortReady || Tab != "library")
        {
            return;
        }

        int generation = ++_generation;
        _cursor = null;
        _hasMore = true;
        Items.Clear();
        await LoadPageAsync(generation);
    }

    /// <summary>Called by the grid as it nears the end.</summary>
    [RelayCommand]
    public async Task LoadMoreAsync()
    {
        if (_hasMore && !IsLoadingMore && !IsBusy)
        {
            await LoadPageAsync(_generation);
        }
    }

    private async Task LoadPageAsync(int generation)
    {
        IsLoadingMore = true;
        try
        {
            await RunAsync(async () =>
            {
                CatalogBrowsePage page = await session.Catalog.BrowseAsync(Query(), _cursor);
                if (generation != _generation)
                {
                    return;
                }

                foreach (CatalogItem item in page.Items)
                {
                    Items.Add(new MediaCard(item, session));
                }

                Total = page.Total;
                _cursor = page.Page?.NextCursor;
                _hasMore = page.Page?.HasMore == true && !string.IsNullOrEmpty(_cursor);
            });
        }
        finally
        {
            IsLoadingMore = false;
        }
    }

    private CatalogQuery Query() => new()
    {
        LibraryId = Library?.Id,
        SortField = Sort?.Field,
        SortDescending = SortDescending,
        Genre = string.IsNullOrEmpty(Genre) || Genre == "All genres" ? null : Genre,
        NamePrefix = Letter == "All" ? null : Letter,
        PageSize = 60,
    };

    [RelayCommand]
    private void Open(MediaCard? card)
    {
        if (card is not null)
        {
            navigator.Navigate(new DetailRoute(card.ContentId, Library?.Id));
        }
    }
}

/// <summary>"For You": the profile's personalised recommendation rows.</summary>
public sealed partial class ForYouViewModel(AppSession session, INavigator navigator) : ViewModelBase
{
    public ObservableCollection<MediaRow> Rows { get; } = [];

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    [RelayCommand]
    public Task LoadAsync() => RunAsync(async () =>
    {
        IReadOnlyList<RecommendationRow> rows = await session.Catalog.GetForYouAsync();
        Rows.Clear();
        foreach (RecommendationRow row in rows)
        {
            Rows.Add(MediaRow.From(row, session));
        }

        IsEmpty = Rows.Count == 0;
    });

    [RelayCommand]
    private void Open(MediaCard? card)
    {
        if (card is not null)
        {
            navigator.Navigate(new DetailRoute(card.ContentId));
        }
    }
}

/// <summary>The titles of one server collection, as an infinite grid.</summary>
public sealed partial class CollectionViewModel(AppSession session, INavigator navigator) : ViewModelBase
{
    private string? _cursor;
    private bool _hasMore;
    private CollectionRoute? _route;

    public ObservableCollection<MediaCard> Items { get; } = [];

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CountLabel { get; set; } = string.Empty;

    public async Task LoadAsync(CollectionRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);
        _route = route;
        Title = route.Title;
        Items.Clear();
        _cursor = null;
        _hasMore = true;
        await LoadMoreAsync();
    }

    [RelayCommand]
    public async Task LoadMoreAsync()
    {
        if (_route is null || !_hasMore || IsBusy)
        {
            return;
        }

        await RunAsync(async () =>
        {
            CatalogBrowsePage page = await session.Catalog.GetCollectionItemsAsync(_route.CollectionId, _route.LibraryId, _cursor, _route.Personal);
            foreach (CatalogItem item in page.Items)
            {
                Items.Add(new MediaCard(item, session));
            }

            CountLabel = page.Total == 1 ? "1 title" : $"{page.Total:N0} titles";
            _cursor = page.Page?.NextCursor;
            _hasMore = page.Page?.HasMore == true && !string.IsNullOrEmpty(_cursor);
        });
    }

    [RelayCommand]
    private void Open(MediaCard? card)
    {
        if (card is not null)
        {
            navigator.Navigate(new DetailRoute(card.ContentId, _route?.LibraryId));
        }
    }
}

/// <summary>Search across titles and people, debounced as the user types.</summary>
public sealed partial class SearchViewModel(AppSession session, INavigator navigator) : ViewModelBase
{
    private CancellationTokenSource? _pending;

    public ObservableCollection<MediaCard> Results { get; } = [];

    public ObservableCollection<PersonCard> People { get; } = [];

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasSearched { get; set; }

    public bool NoResults => HasSearched && !IsBusy && Results.Count == 0 && People.Count == 0;

    partial void OnQueryChanged(string value)
    {
        _pending?.Cancel();
        var cts = new CancellationTokenSource();
        _pending = cts;
        _ = DebouncedSearchAsync(value, cts.Token);
    }

    private async Task DebouncedSearchAsync(string text, CancellationToken token)
    {
        try
        {
            await Task.Delay(300, token).ConfigureAwait(true);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        await SearchNowAsync(text, token);
    }

    public async Task SearchNowAsync(string text, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            Results.Clear();
            People.Clear();
            HasSearched = false;
            OnPropertyChanged(nameof(NoResults));
            return;
        }

        await RunAsync(async () =>
        {
            Task<CatalogBrowsePage> titles = session.Catalog.SearchAsync(text.Trim(), cancellationToken: token);
            Task<IReadOnlyList<Person>> people = session.Catalog.SearchPeopleAsync(text.Trim(), 12, token);
            await Task.WhenAll(titles, people.ContinueWith(_ => { }, TaskScheduler.Default));
            if (token.IsCancellationRequested)
            {
                return;
            }

            Results.Clear();
            foreach (CatalogItem item in (await titles).Items)
            {
                Results.Add(new MediaCard(item, session));
            }

            People.Clear();
            if (people.IsCompletedSuccessfully)
            {
                foreach (Person p in people.Result)
                {
                    People.Add(new PersonCard(p.Id, p.Name, null, session.Image(p.PhotoUrl)));
                }
            }

            HasSearched = true;
        });
        OnPropertyChanged(nameof(NoResults));
    }

    [RelayCommand]
    private void Open(MediaCard? card)
    {
        if (card is not null)
        {
            navigator.Navigate(new DetailRoute(card.ContentId));
        }
    }

    [RelayCommand]
    private void OpenPerson(PersonCard? person)
    {
        if (person?.PersonId is { } id)
        {
            navigator.Navigate(new PersonRoute(id));
        }
    }
}

/// <summary>Cast, crew or search result person.</summary>
public sealed class PersonCard(string? personId, string name, string? role, Uri? photo)
{
    public string? PersonId { get; } = personId;

    public string Name { get; } = name;

    public string? Role { get; } = role;

    public Uri? Photo { get; } = photo;

    public bool HasPhoto => Photo is not null;

    public bool IsNavigable => PersonId is not null;

    public string Initials => string.Concat(Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => p[0]));
}

public sealed partial class PersonViewModel(AppSession session, INavigator navigator) : ViewModelBase
{
    public ObservableCollection<MediaCard> Filmography { get; } = [];

    [ObservableProperty]
    public partial Person? Person { get; set; }

    public Uri? Photo => session.Image(Person?.PhotoUrl);

    public string Lifespan => Person is null ? string.Empty : string.Join(" – ", new[] { Person.BirthDate, Person.DeathDate }.Where(d => !string.IsNullOrEmpty(d)));

    partial void OnPersonChanged(Person? value)
    {
        OnPropertyChanged(nameof(Photo));
        OnPropertyChanged(nameof(Lifespan));
    }

    public Task LoadAsync(string personId) => RunAsync(async () =>
    {
        Person = await session.Catalog.GetPersonAsync(personId);
        CatalogBrowsePage page = await session.Catalog.GetFilmographyAsync(personId);
        Filmography.Clear();
        foreach (CatalogItem item in page.Items)
        {
            Filmography.Add(new MediaCard(item, session));
        }
    });

    [RelayCommand]
    private void Open(MediaCard? card)
    {
        if (card is not null)
        {
            navigator.Navigate(new DetailRoute(card.ContentId));
        }
    }
}

/// <summary>Device playback and account settings.</summary>
public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly AppSession _session;
    private readonly INavigator _navigator;

    public SettingsViewModel(AppSession session, INavigator navigator)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _navigator = navigator ?? throw new ArgumentNullException(nameof(navigator));
        LocalPreferences p = session.Preferences;
        HardwareDecoding = p.HardwareDecoding;
        AudioPassthrough = p.AudioPassthrough;
        ExclusiveAudio = p.ExclusiveAudio;
        AutoPlayNext = p.AutoPlayNext;
        IntroSkipMode = SkipChoice(p.IntroSkipMode);
        RecapSkipMode = SkipChoice(p.RecapSkipMode);
        CreditsSkipMode = SkipChoice(p.CreditsSkipMode);
        SeekStepSeconds = p.SeekStepSeconds;
        MaxBitrate = BitrateOptions.FirstOrDefault(o => o.Kbps == p.MaxBitrateKbps) ?? BitrateOptions[0];
        StartFullScreen = p.StartPlayerFullScreen;
        RefreshRateMode = RefreshRateModes.FirstOrDefault(c => c.Value == p.RefreshRateMatching) ?? RefreshRateModes[0];
        HdrMode = HdrModes.FirstOrDefault(c => c.Value == p.HdrSwitching) ?? HdrModes[0];
        SubtitleStyle st = p.Subtitles;
        SubtitleSize = SubtitleSizes.FirstOrDefault(o => o.Value == st.SizePercent) ?? SubtitleSizes[2];
        SubtitleColor = SubtitleColors.FirstOrDefault(o => o.Value == st.Color) ?? SubtitleColors[0];
        SubtitleBackground = SubtitleBackgrounds.FirstOrDefault(o => o.Value == st.Background) ?? SubtitleBackgrounds[0];
        SubtitleFont = SubtitleStyle.Fonts.Contains(st.Font) ? st.Font : SubtitleStyle.Fonts[0];
        SubtitleBold = st.Bold;
        SubtitleRaise = st.Raise;
        SubtitleOverrideStyled = st.OverrideStyled;
        _ready = true;
    }

    private readonly bool _ready;

    public IReadOnlyList<Choice<int>> SubtitleSizes { get; } = SubtitleStyle.Sizes.Select(s => new Choice<int>(s.Percent, s.Label)).ToList();

    public IReadOnlyList<Choice<string>> SubtitleColors { get; } = SubtitleStyle.Colors.Select(c => new Choice<string>(c.Color, c.Label)).ToList();

    public IReadOnlyList<Choice<string>> SubtitleBackgrounds { get; } = SubtitleStyle.Backgrounds.Select(b => new Choice<string>(b.Value, b.Label)).ToList();

    public IReadOnlyList<string> SubtitleFonts { get; } = SubtitleStyle.Fonts;

    [ObservableProperty]
    public partial Choice<int> SubtitleSize { get; set; }

    [ObservableProperty]
    public partial Choice<string> SubtitleColor { get; set; }

    [ObservableProperty]
    public partial Choice<string> SubtitleBackground { get; set; }

    [ObservableProperty]
    public partial string SubtitleFont { get; set; }

    [ObservableProperty]
    public partial bool SubtitleBold { get; set; }

    [ObservableProperty]
    public partial double SubtitleRaise { get; set; }

    [ObservableProperty]
    public partial bool SubtitleOverrideStyled { get; set; }

    /// <summary>A sample line drawn with the chosen style.</summary>
    public SubtitleStyle PreviewStyle => _session.Preferences.Subtitles;

    partial void OnSubtitleSizeChanged(Choice<int> value) => SaveSubtitles();

    partial void OnSubtitleColorChanged(Choice<string> value) => SaveSubtitles();

    partial void OnSubtitleBackgroundChanged(Choice<string> value) => SaveSubtitles();

    partial void OnSubtitleFontChanged(string value) => SaveSubtitles();

    partial void OnSubtitleBoldChanged(bool value) => SaveSubtitles();

    partial void OnSubtitleRaiseChanged(double value) => SaveSubtitles();

    partial void OnSubtitleOverrideStyledChanged(bool value) => SaveSubtitles();

    private void SaveSubtitles()
    {
        if (!_ready || SubtitleSize is null || SubtitleColor is null || SubtitleBackground is null || SubtitleFont is null)
        {
            return;
        }

        _session.SavePreferences(_session.Preferences with
        {
            Subtitles = new SubtitleStyle
            {
                SizePercent = SubtitleSize.Value,
                Color = SubtitleColor.Value,
                Background = SubtitleBackground.Value,
                Font = SubtitleFont,
                Bold = SubtitleBold,
                Raise = (int)Math.Round(SubtitleRaise),
                OverrideStyled = SubtitleOverrideStyled,
            },
        });
        OnPropertyChanged(nameof(PreviewStyle));
    }

    public IReadOnlyList<BitrateOption> BitrateOptions { get; } =
    [
        new(null, "Maximum (original quality)"),
        new(80_000, "80 Mbps"),
        new(40_000, "40 Mbps"),
        new(20_000, "20 Mbps"),
        new(10_000, "10 Mbps"),
        new(8_000, "8 Mbps"),
        new(4_000, "4 Mbps"),
        new(2_000, "2 Mbps"),
    ];

    /// <summary>Ask / Always / Never, worded for people.</summary>
    public IReadOnlyList<Choice<string>> SkipModes { get; } =
    [
        new("ask", "Show a Skip button"),
        new("always", "Skip automatically"),
        new("never", "Don't offer"),
    ];

    public IReadOnlyList<Choice<string>> RefreshRateModes { get; } =
    [
        new(nameof(RefreshRateMatching.Off), "Off"),
        new(nameof(RefreshRateMatching.ExactRate), "Match the video (TVs)"),
        new(nameof(RefreshRateMatching.HighestMultiple), "Highest matching rate (monitors)"),
    ];

    public IReadOnlyList<Choice<string>> HdrModes { get; } =
    [
        new(nameof(HdrSwitching.Off), "Leave as it is"),
        new(nameof(HdrSwitching.Auto), "Turn on for HDR videos"),
    ];

    [ObservableProperty]
    public partial Choice<string> RefreshRateMode { get; set; }

    [ObservableProperty]
    public partial Choice<string> HdrMode { get; set; }

    partial void OnRefreshRateModeChanged(Choice<string> value) => Save();

    partial void OnHdrModeChanged(Choice<string> value) => Save();

    private Choice<string> SkipChoice(string? value) => SkipModes.FirstOrDefault(c => c.Value == value) ?? SkipModes[0];

    [ObservableProperty]
    public partial bool HardwareDecoding { get; set; }

    [ObservableProperty]
    public partial bool AudioPassthrough { get; set; }

    [ObservableProperty]
    public partial bool ExclusiveAudio { get; set; }

    [ObservableProperty]
    public partial bool AutoPlayNext { get; set; }

    [ObservableProperty]
    public partial Choice<string> IntroSkipMode { get; set; }

    [ObservableProperty]
    public partial Choice<string> RecapSkipMode { get; set; }

    [ObservableProperty]
    public partial Choice<string> CreditsSkipMode { get; set; }

    [ObservableProperty]
    public partial int SeekStepSeconds { get; set; }

    [ObservableProperty]
    public partial BitrateOption MaxBitrate { get; set; }

    [ObservableProperty]
    public partial bool StartFullScreen { get; set; }

    public string ServerName => _session.Server?.Name ?? string.Empty;

    public string ServerAddress => _session.Server?.BaseUrl ?? string.Empty;

    public string AccountName => _session.Account?.Username ?? string.Empty;

    public string ProfileName => _session.Profile?.Name ?? string.Empty;

    public string AppVersion => _session.Identity.Version;

    public string DeviceName => _session.Identity.DeviceName;

    partial void OnHardwareDecodingChanged(bool value) => Save();

    partial void OnAudioPassthroughChanged(bool value) => Save();

    partial void OnExclusiveAudioChanged(bool value) => Save();

    partial void OnAutoPlayNextChanged(bool value) => Save();

    partial void OnIntroSkipModeChanged(Choice<string> value) => Save();

    partial void OnRecapSkipModeChanged(Choice<string> value) => Save();

    partial void OnCreditsSkipModeChanged(Choice<string> value) => Save();

    partial void OnSeekStepSecondsChanged(int value) => Save();

    partial void OnMaxBitrateChanged(BitrateOption value) => Save();

    partial void OnStartFullScreenChanged(bool value) => Save();

    [RelayCommand]
    private void ChangeServer()
    {
        _session.ForgetActiveServer();
        _navigator.ShowOnboarding();
    }

    private void Save()
    {
        if (MaxBitrate is null || IntroSkipMode is null || RecapSkipMode is null || CreditsSkipMode is null ||
            RefreshRateMode is null || HdrMode is null)
        {
            return;
        }

        _session.SavePreferences(_session.Preferences with
        {
            HardwareDecoding = HardwareDecoding,
            AudioPassthrough = AudioPassthrough,
            ExclusiveAudio = ExclusiveAudio,
            AutoPlayNext = AutoPlayNext,
            IntroSkipMode = IntroSkipMode.Value,
            RecapSkipMode = RecapSkipMode.Value,
            CreditsSkipMode = CreditsSkipMode.Value,
            SeekStepSeconds = Math.Clamp(SeekStepSeconds, 5, 60),
            MaxBitrateKbps = MaxBitrate.Kbps,
            StartPlayerFullScreen = StartFullScreen,
            RefreshRateMatching = RefreshRateMode.Value,
            HdrSwitching = HdrMode.Value,
        });
    }
}

public sealed record BitrateOption(int? Kbps, string Label);

/// <summary>A labelled value for pickers.</summary>
public sealed record Choice<T>(T Value, string Label);
