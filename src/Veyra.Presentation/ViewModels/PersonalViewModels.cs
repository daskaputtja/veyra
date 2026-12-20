using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Veyra.Core.Models;
using Veyra.Presentation.Services;

namespace Veyra.Presentation.ViewModels;

/// <summary>Favourites or watchlist: an infinite grid of the profile's saved titles.</summary>
public sealed partial class SavedListViewModel(AppSession session, INavigator navigator, bool watchlist) : ViewModelBase
{
    private string? _cursor;
    private bool _hasMore = true;

    public ObservableCollection<MediaCard> Items { get; } = [];

    public string Title => watchlist ? "Watchlist" : "Favorites";

    public string EmptyText => watchlist
        ? "Add films and series to your watchlist from their page and they'll wait for you here."
        : "Titles you mark as favourites appear here.";

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    public async Task LoadAsync()
    {
        Items.Clear();
        _cursor = null;
        _hasMore = true;
        await LoadMoreAsync();
        IsEmpty = Items.Count == 0 && !HasError;
    }

    [RelayCommand]
    public async Task LoadMoreAsync()
    {
        if (!_hasMore || IsBusy)
        {
            return;
        }

        await RunAsync(async () =>
        {
            CatalogItemList page = watchlist
                ? await session.Personal.GetWatchlistAsync(_cursor)
                : await session.Personal.GetFavoritesAsync(_cursor);
            foreach (CatalogItem item in page.Items)
            {
                Items.Add(new MediaCard(item, session));
            }

            _cursor = page.Page?.NextCursor;
            _hasMore = page.Page?.HasMore == true && !string.IsNullOrEmpty(_cursor);
        });
    }

    [RelayCommand]
    private void Open(MediaCard? card)
    {
        if (card is not null)
        {
            navigator.Navigate(new DetailRoute(card.ContentId));
        }
    }
}

/// <summary>The profile's own collections (and ones shared with it).</summary>
public sealed partial class MyCollectionsViewModel(AppSession session, INavigator navigator) : ViewModelBase
{
    public ObservableCollection<CollectionCard> Collections { get; } = [];

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    public Task LoadAsync() => RunAsync(async () =>
    {
        IReadOnlyList<PersonalCollection> list = await session.Personal.GetCollectionsAsync();
        Collections.Clear();
        foreach (PersonalCollection c in list)
        {
            Collections.Add(new CollectionCard(c, session));
        }

        IsEmpty = Collections.Count == 0;
    });

    [RelayCommand]
    private void Open(CollectionCard? card)
    {
        if (card is not null)
        {
            navigator.Navigate(new CollectionRoute(card.Id, null, card.Title, Personal: true));
        }
    }
}

public sealed class CalendarEntry(CalendarEvent e, AppSession session)
{
    public CalendarEvent Event { get; } = e;

    public string Title { get; } = e.Title;

    public string Subtitle { get; } = e.Type == "episode" && e.SeasonNumber is { } s && e.EpisodeNumber is { } n
        ? $"S{s} · E{n}" + (string.IsNullOrEmpty(e.EpisodeTitle) ? string.Empty : $"  ·  {e.EpisodeTitle}")
        : e.Type == "movie" ? "Film" : e.Type;

    public string Time { get; } = string.IsNullOrEmpty(e.AirTime) ? string.Empty : e.AirTime;

    public Uri? Poster { get; } = session.Image(e.PosterUrl);

    public bool Watched { get; } = e.Watched;
}

public sealed class CalendarDayGroup(DateOnly date, IReadOnlyList<CalendarEntry> entries, DateOnly today)
{
    public DateOnly Date { get; } = date;

    public string DayName { get; } = date == today ? "Today" : date == today.AddDays(1) ? "Tomorrow" : date.ToString("dddd", CultureInfo.CurrentCulture);

    public string DateLabel { get; } = date.ToString("d MMMM", CultureInfo.CurrentCulture);

    public bool IsToday { get; } = date == today;

    public IReadOnlyList<CalendarEntry> Entries { get; } = entries;

    public bool IsEmpty => Entries.Count == 0;
}

/// <summary>Release calendar, a week at a time (Silo allows up to 31 days per request).</summary>
public sealed partial class CalendarViewModel(AppSession session, INavigator navigator) : ViewModelBase
{
    private DateOnly _weekStart = StartOfWeek(DateOnly.FromDateTime(DateTime.Now));

    public ObservableCollection<CalendarDayGroup> Days { get; } = [];

    public IReadOnlyList<Choice<string>> Filters { get; } =
    [
        new("all", "Everything in my library"), new("following", "Series I follow"), new("favorites", "Favourites"), new("watchlist", "Watchlist"),
    ];

    [ObservableProperty]
    public partial Choice<string> Filter { get; set; } = new("all", "Everything in my library");

    [ObservableProperty]
    public partial string RangeLabel { get; set; } = string.Empty;

    partial void OnFilterChanged(Choice<string> value) => _ = LoadAsync();

    [RelayCommand]
    public Task LoadAsync() => RunAsync(async () =>
    {
        DateOnly end = _weekStart.AddDays(6);
        RangeLabel = $"{_weekStart.ToString("d MMM", CultureInfo.CurrentCulture)} – {end.ToString("d MMM yyyy", CultureInfo.CurrentCulture)}";
        Veyra.Core.Models.Calendar calendar = await session.Personal.GetCalendarAsync(_weekStart, end, Filter?.Value ?? "all", TimeZoneId());
        var byDate = calendar.Events.ToDictionary(d => d.Date, d => d.Items);
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        Days.Clear();
        for (int i = 0; i < 7; i++)
        {
            DateOnly date = _weekStart.AddDays(i);
            string key = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            IReadOnlyList<CalendarEvent> events = byDate.TryGetValue(key, out IReadOnlyList<CalendarEvent>? list) ? list : [];
            Days.Add(new CalendarDayGroup(date, events.Select(e => new CalendarEntry(e, session)).ToList(), today));
        }
    });

    [RelayCommand]
    private Task PreviousWeekAsync()
    {
        _weekStart = _weekStart.AddDays(-7);
        return LoadAsync();
    }

    [RelayCommand]
    private Task NextWeekAsync()
    {
        _weekStart = _weekStart.AddDays(7);
        return LoadAsync();
    }

    [RelayCommand]
    private Task ThisWeekAsync()
    {
        _weekStart = StartOfWeek(DateOnly.FromDateTime(DateTime.Now));
        return LoadAsync();
    }

    [RelayCommand]
    private void Open(CalendarEntry? entry)
    {
        if (entry is not null)
        {
            navigator.Navigate(new DetailRoute(entry.Event.ContentId));
        }
    }

    private static DateOnly StartOfWeek(DateOnly day)
    {
        int offset = ((int)day.DayOfWeek - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        return day.AddDays(-offset);
    }

    /// <summary>The IANA zone for this PC (Silo expects IANA names; Windows uses its own).</summary>
    private static string? TimeZoneId() =>
        TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out string? iana) ? iana
        : TimeZoneInfo.Local.HasIanaId ? TimeZoneInfo.Local.Id : null;
}

public sealed partial class NotificationRow(NotificationItem item, AppSession session) : ObservableObject
{
    public NotificationItem Item { get; } = item;

    public string Title { get; } = item.SeriesTitle ?? item.EpisodeTitle ?? "Notification";

    public string Subtitle { get; } = item.Type switch
    {
        "new_episode" or "episode_available" when item.SeasonNumber is { } s && item.EpisodeNumber is { } e =>
            $"New episode · S{s} · E{e}" + (string.IsNullOrEmpty(item.EpisodeTitle) ? string.Empty : $"  ·  {item.EpisodeTitle}"),
        _ when item.SeasonNumber is { } s && item.EpisodeNumber is { } e => $"S{s} · E{e}  ·  {item.EpisodeTitle}",
        _ => item.Type.Replace('_', ' '),
    };

    public string When { get; } = Relative(item.CreatedAt);

    public Uri? Poster { get; } = session.Image(item.PosterUrl);

    [ObservableProperty]
    public partial bool IsUnread { get; set; } = item.IsUnread;

    private static string Relative(DateTimeOffset at)
    {
        TimeSpan ago = DateTimeOffset.UtcNow - at;
        return ago.TotalMinutes < 1 ? "Just now"
            : ago.TotalHours < 1 ? $"{(int)ago.TotalMinutes}m ago"
            : ago.TotalDays < 1 ? $"{(int)ago.TotalHours}h ago"
            : ago.TotalDays < 7 ? $"{(int)ago.TotalDays}d ago"
            : at.LocalDateTime.ToString("d MMM", CultureInfo.CurrentCulture);
    }
}

/// <summary>The notification inbox.</summary>
public sealed partial class NotificationsViewModel(AppSession session, INavigator navigator) : ViewModelBase
{
    private string? _cursor;
    private string? _readCutoff;
    private bool _hasMore = true;

    public ObservableCollection<NotificationRow> Items { get; } = [];

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    /// <summary>Raised when the unread count may have changed.</summary>
    public event EventHandler? UnreadChanged;

    public async Task LoadAsync()
    {
        Items.Clear();
        _cursor = null;
        _hasMore = true;
        await LoadMoreAsync();
        IsEmpty = Items.Count == 0 && !HasError;
    }

    [RelayCommand]
    public async Task LoadMoreAsync()
    {
        if (!_hasMore || IsBusy)
        {
            return;
        }

        await RunAsync(async () =>
        {
            NotificationListOutputBody page = await session.Personal.GetNotificationsAsync(_cursor);
            _readCutoff ??= page.ReadCutoff;
            foreach (NotificationItem item in page.Items)
            {
                Items.Add(new NotificationRow(item, session));
            }

            _cursor = page.Page?.NextCursor;
            _hasMore = page.Page?.HasMore == true && !string.IsNullOrEmpty(_cursor);
        });
    }

    [RelayCommand]
    private async Task MarkAllReadAsync()
    {
        if (_readCutoff is { } cutoff && await RunAsync(() => session.Personal.MarkAllNotificationsReadAsync(cutoff)))
        {
            foreach (NotificationRow row in Items)
            {
                row.IsUnread = false;
            }

            UnreadChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private async Task OpenAsync(NotificationRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (row.IsUnread && await RunAsync(() => session.Personal.MarkNotificationReadAsync(row.Item.Id)))
        {
            row.IsUnread = false;
            UnreadChanged?.Invoke(this, EventArgs.Empty);
        }

        string? target = row.Item.EpisodeId ?? row.Item.SeriesId;
        if (target is not null)
        {
            navigator.Navigate(new DetailRoute(target, row.Item.LibraryId));
        }
    }
}

/// <summary>A title that can be requested, or that is already requested or available.</summary>
public sealed partial class RequestCard(RequestMediaResult result) : ObservableObject
{
    public RequestMediaResult Result { get; private set; } = result;

    public string Title => Result.Title;

    public string Subtitle => string.Join("  ·  ", new[] { Result.Year?.ToString(CultureInfo.InvariantCulture), Result.MediaType == "series" ? "Series" : "Film" }
        .Where(x => !string.IsNullOrEmpty(x)));

    public Uri? Poster => RequestStates.TmdbImage(Result.PosterPath);

    public string? Overview => Result.Overview;

    public bool IsInLibrary => Result.Availability == "available" && Result.LibraryContentId is not null;

    public bool CanRequest => !IsInLibrary && Result.Request?.Requestable == true;

    public bool IsRequested => Result.Request?.RequestId is not null || Result.Request?.State is not null;

    public bool CanFollow => IsRequested && Result.Request?.RequestedByViewer != true;

    public bool IsFollowing => Result.Request?.Following == true;

    public string StatusLabel => IsInLibrary ? "In your library"
        : IsRequested ? RequestStates.Label(Result.Request?.State, Result.Request?.Status, null)
        : Result.Request?.Requestable == true ? string.Empty
        : Result.Request?.Reason switch
        {
            "quota_exceeded" => "Request limit reached",
            "blocked" => "Can't be requested",
            "requests_disabled" => "Requests are off",
            _ => string.Empty,
        };

    public bool HasStatus => StatusLabel.Length > 0;

    public void Update(RequestMediaResult updated)
    {
        Result = updated;
        OnPropertyChanged(string.Empty);
    }
}

public sealed class RequestRowGroup(string title, IReadOnlyList<RequestCard> cards)
{
    public string Title { get; } = title;

    public IReadOnlyList<RequestCard> Cards { get; } = cards;
}

public sealed class MyRequestRow(MediaRequest request)
{
    public MediaRequest Request { get; } = request;

    public string Title => Request.Title;

    public string Subtitle => string.Join("  ·  ", new[] { Request.Year?.ToString(CultureInfo.InvariantCulture), Request.MediaType == "series" ? "Series" : "Film",
        Request.CreatedAt.LocalDateTime.ToString("d MMM yyyy", CultureInfo.CurrentCulture) }.Where(x => !string.IsNullOrEmpty(x)));

    public string Status => RequestStates.Label(Request.State, Request.Status, Request.Outcome);

    public string? Reason => Request.OutcomeReason;

    public Uri? Poster => Request.PosterUrl is { Length: > 0 } url && Uri.TryCreate(url, UriKind.Absolute, out Uri? u) ? u : RequestStates.TmdbImage(Request.PosterPath);

    public bool CanCancel => (Request.State ?? Request.Status) is "pending" && Request.Outcome == "active";

    public bool IsInLibrary => Request.LibraryContentId is not null && (Request.State ?? Request.Status) is "available" or "completed";
}

/// <summary>Requests: discover what's popular, search TMDB, and follow your own requests.</summary>
public sealed partial class RequestsViewModel(AppSession session, INavigator navigator) : ViewModelBase
{
    private CancellationTokenSource? _search;

    public ObservableCollection<RequestRowGroup> DiscoverRows { get; } = [];

    public ObservableCollection<RequestCard> SearchResults { get; } = [];

    public ObservableCollection<MyRequestRow> MyRequests { get; } = [];

    /// <summary><c>discover</c> or <c>mine</c>.</summary>
    [ObservableProperty]
    public partial string Tab { get; set; } = "discover";

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSearching { get; set; }

    [ObservableProperty]
    public partial bool IsUnavailable { get; set; }

    [ObservableProperty]
    public partial RequestCard? Selected { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    public bool IsDiscoverTab => Tab == "discover";

    public bool IsMineTab => Tab == "mine";

    public bool ShowDiscover => IsDiscoverTab && !IsSearching;

    public bool NoRequests => IsMineTab && MyRequests.Count == 0 && !IsBusy;

    partial void OnTabChanged(string value)
    {
        OnPropertyChanged(nameof(IsDiscoverTab));
        OnPropertyChanged(nameof(IsMineTab));
        OnPropertyChanged(nameof(ShowDiscover));
        if (value == "mine")
        {
            _ = LoadMineAsync();
        }
    }

    partial void OnIsSearchingChanged(bool value) => OnPropertyChanged(nameof(ShowDiscover));

    partial void OnQueryChanged(string value)
    {
        _search?.Cancel();
        var cts = new CancellationTokenSource();
        _search = cts;
        _ = SearchAfterPauseAsync(value, cts.Token);
    }

    public async Task LoadAsync(string? query)
    {
        FeatureStatus status;
        try
        {
            status = await session.Personal.GetRequestStatusAsync();
        }
        catch (Veyra.Core.Http.SiloApiException)
        {
            IsUnavailable = true;
            return;
        }

        IsUnavailable = !status.IsAvailable;
        if (IsUnavailable)
        {
            return;
        }

        await RunAsync(async () =>
        {
            DiscoverRows.Clear();
            foreach (DiscoverSection section in await session.Personal.GetRequestDiscoverAsync())
            {
                DiscoverRows.Add(new RequestRowGroup(section.Title, section.Results.Select(r => new RequestCard(r)).ToList()));
            }
        });

        if (!string.IsNullOrWhiteSpace(query))
        {
            Query = query;
        }
    }

    private async Task SearchAfterPauseAsync(string text, CancellationToken token)
    {
        try
        {
            await Task.Delay(350, token).ConfigureAwait(true);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        IsSearching = !string.IsNullOrWhiteSpace(text);
        SearchResults.Clear();
        if (!IsSearching)
        {
            return;
        }

        await RunAsync(async () =>
        {
            RequestMediaPage page = await session.Personal.SearchRequestableAsync(text.Trim(), 1, token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            foreach (RequestMediaResult r in page.Results.Where(r => r.MediaType is "movie" or "series"))
            {
                SearchResults.Add(new RequestCard(r));
            }
        });
    }

    [RelayCommand]
    private async Task LoadMineAsync()
    {
        await RunAsync(async () =>
        {
            MediaRequestCollection mine = await session.Personal.GetMyRequestsAsync();
            MyRequests.Clear();
            foreach (MediaRequest r in mine.Items)
            {
                MyRequests.Add(new MyRequestRow(r));
            }
        });
        OnPropertyChanged(nameof(NoRequests));
    }

    [RelayCommand]
    private void Select(RequestCard? card)
    {
        if (card is null)
        {
            return;
        }

        if (card.IsInLibrary)
        {
            navigator.Navigate(new DetailRoute(card.Result.LibraryContentId!));
            return;
        }

        Message = null;
        Selected = card;
    }

    [RelayCommand]
    private void CloseDetails() => Selected = null;

    [RelayCommand]
    private async Task RequestAsync(RequestCard? card)
    {
        card ??= Selected;
        if (card is null || !card.CanRequest)
        {
            return;
        }

        if (await RunAsync(async () =>
            {
                MediaRequest created = await session.Personal.CreateRequestAsync(card.Result);
                card.Update(card.Result with
                {
                    Request = (card.Result.Request ?? new RequestMediaState(false, true, true, null, null, null, null)) with
                    {
                        Requestable = false,
                        RequestedByViewer = true,
                        Following = true,
                        RequestId = created.Id,
                        State = created.State ?? created.Status,
                        Status = created.Status,
                    },
                });
            }))
        {
            Message = $"Requested {card.Title}. You'll get a notification when it's ready.";
        }
    }

    [RelayCommand]
    private async Task ToggleFollowAsync(RequestCard? card)
    {
        card ??= Selected;
        if (card?.Result.Request is not { } state)
        {
            return;
        }

        bool follow = !state.Following;
        if (await RunAsync(() => session.Personal.FollowAsync(card.Result, follow)))
        {
            card.Update(card.Result with { Request = state with { Following = follow } });
            Message = follow ? "We'll let you know when it's available." : null;
        }
    }

    [RelayCommand]
    private async Task CancelAsync(MyRequestRow? row)
    {
        if (row is not null && row.CanCancel && await RunAsync(() => session.Personal.CancelRequestAsync(row.Request.Id)))
        {
            await LoadMineAsync();
        }
    }

    [RelayCommand]
    private void OpenRequest(MyRequestRow? row)
    {
        if (row?.Request.LibraryContentId is { } id && row.IsInLibrary)
        {
            navigator.Navigate(new DetailRoute(id));
        }
    }
}

public sealed class HistoryRow(HistoryCard card, AppSession session)
{
    public HistoryCard Card { get; } = card;

    public string Title { get; } = card.IsEpisode && card.SeriesTitle is { } s ? s : card.Title;

    public string Subtitle { get; } = card.IsEpisode
        ? $"Season {card.SeasonNumber} Episode {card.EpisodeNumber}  ·  {card.Title}"
        : card.Year?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    public string When { get; } = card.Watch.WatchedAt.LocalDateTime.ToString("ddd d MMM yyyy, HH:mm", CultureInfo.CurrentCulture);

    public string Detail { get; } = (card.Watch.Completed ? "Finished" : $"Watched {Format.Duration(card.Watch.DurationSeconds)}")
        + (card.Watch.Source is "import" ? "  ·  imported" : card.Watch.Source is "manual" ? "  ·  marked watched" : string.Empty);

    public Uri? Image { get; } = session.Image(card.BackdropUrl ?? card.SeriesBackdropUrl ?? card.PosterUrl);
}

/// <summary>Watch history, optionally narrowed to one title (a film, or a series and its episodes).</summary>
public sealed partial class HistoryViewModel(AppSession session, INavigator navigator) : ViewModelBase
{
    private const int MaxPagesWhenFiltered = 10;
    private string? _cursor;
    private bool _hasMore = true;
    private string? _filterId;

    public ObservableCollection<HistoryRow> Items { get; } = [];

    [ObservableProperty]
    public partial string Title { get; set; } = "History";

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    public async Task LoadAsync(string? contentId, string? title)
    {
        _filterId = contentId;
        Title = title is null ? "History" : $"Play history · {title}";
        Items.Clear();
        _cursor = null;
        _hasMore = true;
        int pages = 0;
        do
        {
            await LoadMoreAsync();
            pages++;
        }
        while (_filterId is not null && _hasMore && pages < MaxPagesWhenFiltered && !HasError);

        IsEmpty = Items.Count == 0 && !HasError;
    }

    [RelayCommand]
    public async Task LoadMoreAsync()
    {
        if (!_hasMore || IsBusy)
        {
            return;
        }

        await RunAsync(async () =>
        {
            HistoryCollection page = await session.Personal.GetHistoryAsync(_cursor);
            foreach (HistoryCard card in page.Items)
            {
                if (_filterId is null || card.ContentId == _filterId || card.SeriesId == _filterId)
                {
                    Items.Add(new HistoryRow(card, session));
                }
            }

            _cursor = page.Page?.NextCursor;
            _hasMore = page.Page?.HasMore == true && !string.IsNullOrEmpty(_cursor);
        });
    }

    [RelayCommand]
    private void Open(HistoryRow? row)
    {
        if (row is not null)
        {
            navigator.Navigate(new DetailRoute(row.Card.ContentId));
        }
    }
}
