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

/// <summary>A poster on the calendar: series, "S1 · E3 · TITLE" and the local air time, as on Silo's calendar.</summary>
public sealed class CalendarEntry(CalendarEvent e, AppSession session)
{
    public CalendarEvent Event { get; } = e;

    public string Title { get; } = e.Title;

    public string Subtitle { get; } = CalendarText.Episode(e);

    public string Time { get; } = CalendarText.Time(e);

    public Uri? Poster { get; } = session.Image(e.PosterUrl);

    public string Initials { get; } = string.Concat(e.Title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));

    /// <summary>FINALE, NEW SEASON, PREMIERE…: the first badge the server gives, if any.</summary>
    public string? Badge { get; } = CalendarText.Badge(e.Badges);

    public bool HasBadge => Badge is not null;

    public bool Watched { get; } = e.Watched;

    public double Opacity => Watched ? 0.55 : 1;

    /// <summary>Clicking opens the series (for an episode) so seasons can be browsed.</summary>
    public string TitleId { get; } = string.IsNullOrEmpty(e.SeriesId) ? e.ContentId : e.SeriesId;
}

public static class CalendarText
{
    public static string Episode(CalendarEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Type == "movie")
        {
            return "FILM";
        }

        var parts = new List<string>(3);
        if (e.SeasonNumber is { } s)
        {
            parts.Add($"S{s}");
        }

        if (e.EpisodeNumber is { } n)
        {
            parts.Add($"E{n}");
        }

        if (!string.IsNullOrWhiteSpace(e.EpisodeTitle))
        {
            parts.Add(e.EpisodeTitle.ToUpper(CultureInfo.CurrentCulture));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Local time like "9:00PM"; empty when only the day is known.</summary>
    public static string Time(CalendarEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e.AirAt is { } at ? at.ToLocalTime().ToString("h:mmtt", CultureInfo.InvariantCulture) : e.AirTime ?? string.Empty;
    }

    public static string? Badge(IReadOnlyList<string>? badges) =>
        badges?.FirstOrDefault(b => !string.IsNullOrWhiteSpace(b)) is { } b ? b.Replace('_', ' ').ToUpperInvariant() : null;

    /// <summary>"Monday, December 14th".</summary>
    public static string DayHeading(DateOnly date)
    {
        int d = date.Day;
        string suffix = (d % 100) is 11 or 12 or 13 ? "th" : (d % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
        return date.ToString("dddd, MMMM ", CultureInfo.CurrentCulture) + d.ToString(CultureInfo.CurrentCulture) + suffix;
    }

    /// <summary>"Dec 14 – 20, 2026", or across months/years "Dec 28 – Jan 3, 2027".</summary>
    public static string WeekRange(DateOnly start, DateOnly end)
    {
        CultureInfo c = CultureInfo.CurrentCulture;
        if (start.Year != end.Year)
        {
            return $"{start.ToString("MMM d, yyyy", c)} – {end.ToString("MMM d, yyyy", c)}";
        }

        return start.Month == end.Month
            ? $"{start.ToString("MMM d", c)} – {end.Day.ToString(c)}, {end.Year.ToString(c)}"
            : $"{start.ToString("MMM d", c)} – {end.ToString("MMM d", c)}, {end.Year.ToString(c)}";
    }
}

/// <summary>One day in the strip across the top of the calendar.</summary>
public sealed partial class CalendarDayChip(DateOnly date, bool hasEvents, bool isToday) : ObservableObject
{
    public DateOnly Date { get; } = date;

    public string DayName { get; } = date.ToString("ddd", CultureInfo.CurrentCulture).ToUpper(CultureInfo.CurrentCulture);

    public string Number { get; } = date.Day.ToString(CultureInfo.CurrentCulture);

    public bool HasEvents { get; } = hasEvents;

    public bool IsToday { get; } = isToday;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>A day with releases: heading and its posters.</summary>
public sealed class CalendarDayGroup(DateOnly date, IReadOnlyList<CalendarEntry> entries)
{
    public DateOnly Date { get; } = date;

    public string Heading { get; } = CalendarText.DayHeading(date);

    public IReadOnlyList<CalendarEntry> Entries { get; } = entries;
}

/// <summary>A pill in the Following / Trending / All switch.</summary>
public sealed partial class CalendarFilterOption(string value, string label) : ObservableObject
{
    public string Value { get; } = value;

    public string Label { get; } = label;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>Release calendar a week at a time, laid out like Silo's web calendar.</summary>
public sealed partial class CalendarViewModel(AppSession session, INavigator navigator) : ViewModelBase
{
    private DateOnly _weekStart = StartOfWeek(DateOnly.FromDateTime(DateTime.Now));
    private int _generation;

    /// <summary>Raised after a load, with the day to scroll to (today, if it is in the week).</summary>
    public event EventHandler<CalendarDayGroup?>? Loaded;

    public ObservableCollection<CalendarDayChip> Week { get; } = [];

    public ObservableCollection<CalendarDayGroup> Days { get; } = [];

    public IReadOnlyList<CalendarFilterOption> Filters { get; } =
    [
        new("following", "Following"), new("trending", "Trending"), new("all", "All"),
    ];

    public IReadOnlyList<Choice<string?>> Libraries { get; } =
    [
        new(null, "All Libraries"),
        .. session.Libraries.Where(l => l.Kind == LibraryKind.Video).Select(l => new Choice<string?>(l.Id, l.Name)),
    ];

    [ObservableProperty]
    public partial Choice<string?>? Library { get; set; }

    [ObservableProperty]
    public partial string RangeLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    public string EmptyMessage => SelectedFilter.Value == "following"
        ? "Nothing from the series you follow airs this week. Try Trending or All."
        : "Nothing airs this week.";

    private CalendarFilterOption SelectedFilter => Filters.FirstOrDefault(f => f.IsSelected) ?? Filters[0];

    partial void OnLibraryChanged(Choice<string?>? value) => _ = LoadAsync();

    [RelayCommand]
    private Task SelectFilterAsync(CalendarFilterOption? option)
    {
        if (option is null || option.IsSelected)
        {
            return Task.CompletedTask;
        }

        foreach (CalendarFilterOption f in Filters)
        {
            f.IsSelected = ReferenceEquals(f, option);
        }

        if (session.Preferences.CalendarFilter != option.Value)
        {
            session.SavePreferences(session.Preferences with { CalendarFilter = option.Value });
        }

        OnPropertyChanged(nameof(EmptyMessage));
        return LoadAsync();
    }

    [RelayCommand]
    public Task LoadAsync()
    {
        if (!Filters.Any(f => f.IsSelected))
        {
            (Filters.FirstOrDefault(f => f.Value == session.Preferences.CalendarFilter) ?? Filters[0]).IsSelected = true;
            OnPropertyChanged(nameof(EmptyMessage));
        }

        int generation = ++_generation;
        return RunAsync(async () =>
        {
            DateOnly start = _weekStart;
            DateOnly end = start.AddDays(6);
            RangeLabel = CalendarText.WeekRange(start, end);
            Veyra.Core.Models.Calendar calendar = await session.Personal.GetCalendarAsync(start, end, SelectedFilter.Value, TimeZoneId(), Library?.Value);
            if (generation != _generation)
            {
                return; // a newer week or filter was asked for meanwhile
            }

            var byDate = calendar.Events.GroupBy(d => d.Date).ToDictionary(g => g.Key, g => g.SelectMany(d => d.Items).ToList());
            DateOnly today = DateOnly.FromDateTime(DateTime.Now);
            Week.Clear();
            Days.Clear();
            CalendarDayGroup? scrollTo = null;
            for (int i = 0; i < 7; i++)
            {
                DateOnly date = start.AddDays(i);
                string key = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                List<CalendarEvent> events = byDate.TryGetValue(key, out List<CalendarEvent>? list) ? list : [];
                var chip = new CalendarDayChip(date, events.Count > 0, date == today) { IsSelected = date == today };
                Week.Add(chip);
                if (events.Count > 0)
                {
                    var group = new CalendarDayGroup(date, events.OrderBy(e => e.AirAt ?? DateTimeOffset.MaxValue).Select(e => new CalendarEntry(e, session)).ToList());
                    Days.Add(group);
                    if (date == today)
                    {
                        scrollTo = group;
                    }
                }
            }

            IsEmpty = Days.Count == 0;
            Loaded?.Invoke(this, scrollTo);
        });
    }

    /// <summary>Selects a day in the strip; returns its section to scroll to, if it has releases.</summary>
    public CalendarDayGroup? SelectDay(CalendarDayChip? chip)
    {
        if (chip is null)
        {
            return null;
        }

        foreach (CalendarDayChip c in Week)
        {
            c.IsSelected = ReferenceEquals(c, chip);
        }

        return Days.FirstOrDefault(d => d.Date == chip.Date);
    }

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
    private Task TodayAsync()
    {
        _weekStart = StartOfWeek(DateOnly.FromDateTime(DateTime.Now));
        return LoadAsync();
    }

    [RelayCommand]
    private void Open(CalendarEntry? entry)
    {
        if (entry is not null)
        {
            navigator.Navigate(new DetailRoute(entry.TitleId));
        }
    }

    /// <summary>Weeks run Monday to Sunday, as on Silo.</summary>
    private static DateOnly StartOfWeek(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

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
