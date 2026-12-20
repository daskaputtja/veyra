using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Veyra.Core.Catalog;
using Veyra.Core.Models;
using Veyra.Core.Playback;
using Veyra.Presentation.Services;

namespace Veyra.Presentation.ViewModels;

/// <summary>Movie, series, season or episode page.</summary>
public sealed partial class DetailViewModel(AppSession session, INavigator navigator) : ViewModelBase
{
    private string? _libraryId;

    public ObservableCollection<PersonCard> Cast { get; } = [];

    public ObservableCollection<SeasonTab> Seasons { get; } = [];

    public ObservableCollection<EpisodeRow> Episodes { get; } = [];

    public ObservableCollection<MediaCard> Similar { get; } = [];

    public ObservableCollection<VersionChoice> Versions { get; } = [];

    [ObservableProperty]
    public partial CatalogItemDetail? Item { get; set; }

    [ObservableProperty]
    public partial SeasonTab? SelectedSeason { get; set; }

    [ObservableProperty]
    public partial VersionChoice? SelectedVersion { get; set; }

    [ObservableProperty]
    public partial bool IsFavorite { get; set; }

    [ObservableProperty]
    public partial bool InWatchlist { get; set; }

    [ObservableProperty]
    public partial bool IsPlayed { get; set; }

    public string Title => Item?.Title ?? string.Empty;

    public Uri? Backdrop => session.Image(Item?.BackdropUrl);

    public Uri? Poster => session.Image(Item?.PosterUrl);

    public Uri? Logo => session.Image(Item?.LogoUrl);

    public bool HasLogo => Logo is not null;

    public string? Tagline => Item?.Tagline;

    public string? Overview => Item?.Overview;

    public bool IsSeries => Item?.IsSeries == true;

    public bool IsEpisode => Item?.IsEpisode == true;

    public bool CanPlay => Item is not null && (Item.IsPlayableLeaf || Item.PlayContentId is not null);

    /// <summary>"2021 · 2h 14m · PG-13 · Drama, Thriller".</summary>
    public string MetaLine
    {
        get
        {
            if (Item is null)
            {
                return string.Empty;
            }

            var parts = new List<string?>
            {
                Item.IsEpisode && Item.SeasonNumber is { } s && Item.EpisodeNumber is { } e ? $"Season {s} · Episode {e}" : null,
                Item.Year?.ToString(CultureInfo.InvariantCulture),
                Item.IsSeries && Item.SeasonCount is { } sc ? (sc == 1 ? "1 season" : $"{sc} seasons") : Format.Runtime(Item.Runtime),
                Item.ContentRating,
                Item.Genres.Count > 0 ? string.Join(", ", Item.Genres.Take(3)) : null,
            };
            return string.Join("  ·  ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        }
    }

    public string RatingsLine => Item is null ? string.Empty : string.Join("    ", Item.Ratings.Select(r => $"{r.Name} {r.Display}"));

    public string? Directors => Item is null || !Item.Directors.Any() ? null : string.Join(", ", Item.Directors.Select(d => d.Name));

    public string? Writers => Item is null || !Item.Writers.Any() ? null : string.Join(", ", Item.Writers.Select(d => d.Name).Distinct());

    public string? Studios => Item?.Studios is { Count: > 0 } s ? string.Join(", ", s) : Item?.Networks is { Count: > 0 } n ? string.Join(", ", n) : null;

    public double ResumePosition => Item?.UserData?.PositionSeconds ?? Item?.PositionSeconds ?? 0;

    public bool CanResume => ResumePosition > 30 && !IsPlayed;

    /// <summary>"Resume · 42m left", "Play S1 · E3" or "Play".</summary>
    public string PlayLabel
    {
        get
        {
            if (Item is null)
            {
                return "Play";
            }

            double duration = Item.UserData?.DurationSeconds ?? Item.DurationSeconds ?? (Item.Runtime ?? 0) * 60.0;
            if (CanResume && duration > 0)
            {
                return $"Resume · {Format.Remaining(ResumePosition, duration)}";
            }

            if (Item.IsSeries && _nextEpisodeLabel is { } next)
            {
                return CanResume ? $"Resume {next}" : $"Play {next}";
            }

            return "Play";
        }
    }

    public string TechLine => SelectedVersion?.Version.Summary ?? string.Empty;

    /// <summary>The app's Watch Party, for the "Watch together" action.</summary>
    public PartyService? Party { get; init; }

    /// <summary>Start a party with this title, or put it up in the party you host.</summary>
    public bool CanWatchTogether => Party is not null && CanPlay && (!Party.InParty || Party.Current?.Room.IsHost == true);

    public string WatchTogetherLabel => Party?.InParty == true ? "Watch together" : "Start a Watch Party";

    [RelayCommand]
    private async Task WatchTogetherAsync()
    {
        if (Party is null || Item is not { } item)
        {
            return;
        }

        bool ok = await RunAsync(async () =>
        {
            if (!Party.InParty)
            {
                await Party.CreateAsync();
            }

            string target = item.IsPlayableLeaf ? item.ContentId : item.PlayContentId ?? item.ContentId;
            await Party.StageAsync(target, item.IsPlayableLeaf ? SelectedVersion?.Version.FileId : null, _libraryId);
        });
        if (ok)
        {
            navigator.Navigate(new WatchPartyRoute());
        }
    }

    public bool HasMultipleVersions => Versions.Count > 1;

    private string? _nextEpisodeLabel;

    partial void OnItemChanged(CatalogItemDetail? value) => OnPropertyChanged(string.Empty);

    partial void OnSelectedVersionChanged(VersionChoice? value) => OnPropertyChanged(nameof(TechLine));

    partial void OnSelectedSeasonChanged(SeasonTab? value)
    {
        if (value is not null)
        {
            _ = LoadEpisodesAsync(value);
        }
    }

    public Task LoadAsync(string contentId, string? libraryId) => RunAsync(async () =>
    {
        _libraryId = libraryId;
        CatalogItemDetail item = await session.Catalog.GetItemAsync(contentId, libraryId);
        Versions.Clear();
        foreach (FileVersion v in item.Versions)
        {
            Versions.Add(new VersionChoice(v));
        }

        SelectedVersion = Versions.FirstOrDefault();
        Cast.Clear();
        foreach (CastCredit c in item.Cast.OrderBy(c => c.Order).Take(30))
        {
            Cast.Add(new PersonCard(c.PersonId, c.Name, c.Character, session.Image(c.PhotoUrl)));
        }

        IsFavorite = item.UserState?.IsFavorite == true;
        InWatchlist = item.UserState?.InWatchlist == true;
        IsPlayed = item.UserState?.Played == true || item.UserData?.Played == true;
        Item = item;

        if (item.IsSeries)
        {
            await LoadSeasonsAsync(item);
        }

        _ = LoadSimilarAsync(item.ContentId);
    });

    private async Task LoadSeasonsAsync(CatalogItemDetail series)
    {
        IReadOnlyList<Season> seasons = await session.Catalog.GetSeasonsAsync(series.ContentId, _libraryId);
        Seasons.Clear();
        foreach (Season s in seasons)
        {
            Seasons.Add(new SeasonTab(s));
        }

        Season? initial = CatalogService.InitialSeason(seasons, series.PlaySeasonNumber);
        SelectedSeason = Seasons.FirstOrDefault(t => t.Season == initial);
    }

    private async Task LoadEpisodesAsync(SeasonTab tab)
    {
        if (Item is not { } series)
        {
            return;
        }

        await RunAsync(async () =>
        {
            IReadOnlyList<Episode> episodes = await session.Catalog.GetEpisodesAsync(series.ContentId, tab.Season.SeasonNumber, _libraryId);
            Episodes.Clear();
            foreach (Episode e in episodes)
            {
                Episodes.Add(new EpisodeRow(e, session.Image(e.StillUrl), e.ContentId == series.PlayContentId));
            }

            EpisodeRow? next = Episodes.FirstOrDefault(e => e.IsNextUp);
            _nextEpisodeLabel = next is null ? null : $"S{next.Episode.SeasonNumber} · E{next.Episode.EpisodeNumber}";
            OnPropertyChanged(nameof(PlayLabel));
        });
    }

    private async Task LoadSimilarAsync(string contentId)
    {
        try
        {
            IReadOnlyList<CatalogItem> similar = await session.Catalog.GetSimilarAsync(contentId, 16);
            Similar.Clear();
            foreach (CatalogItem item in similar)
            {
                Similar.Add(new MediaCard(item, session));
            }
        }
        catch (Core.Http.SiloApiException)
        {
            // "More like this" is optional.
        }
    }

    [RelayCommand]
    private void Play() => StartPlayback(resume: true);

    [RelayCommand]
    private void PlayFromBeginning() => StartPlayback(resume: false);

    private void StartPlayback(bool resume)
    {
        if (Item is not { } item)
        {
            return;
        }

        string target = item.IsPlayableLeaf ? item.ContentId : item.PlayContentId ?? item.ContentId;
        navigator.Navigate(new PlayerRoute(new PlayRequest(target)
        {
            FileId = item.IsPlayableLeaf ? SelectedVersion?.Version.FileId : null,
            Resume = resume,
            BandwidthCapKbps = session.Preferences.MaxBitrateKbps,
        }));
    }

    [RelayCommand]
    private void PlayEpisode(EpisodeRow? row)
    {
        if (row is not null)
        {
            navigator.Navigate(new PlayerRoute(new PlayRequest(row.Episode.ContentId) { BandwidthCapKbps = session.Preferences.MaxBitrateKbps }));
        }
    }

    [RelayCommand]
    private void OpenEpisode(EpisodeRow? row)
    {
        if (row is not null)
        {
            navigator.Navigate(new DetailRoute(row.Episode.ContentId, _libraryId));
        }
    }

    [RelayCommand]
    private void OpenSeries()
    {
        if (Item?.SeriesId is { } id)
        {
            navigator.Navigate(new DetailRoute(id, _libraryId));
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

    [RelayCommand]
    private void OpenSimilar(MediaCard? card)
    {
        if (card is not null)
        {
            navigator.Navigate(new DetailRoute(card.ContentId));
        }
    }

    [RelayCommand]
    private async Task ToggleFavoriteAsync()
    {
        if (Item is null)
        {
            return;
        }

        bool target = !IsFavorite;
        IsFavorite = target;
        if (!await RunAsync(() => session.Catalog.SetFavoriteAsync(Item.ContentId, target)))
        {
            IsFavorite = !target;
        }
    }

    [RelayCommand]
    private async Task ToggleWatchlistAsync()
    {
        if (Item is null)
        {
            return;
        }

        bool target = !InWatchlist;
        InWatchlist = target;
        if (!await RunAsync(() => session.Catalog.SetWatchlistAsync(Item.ContentId, target)))
        {
            InWatchlist = !target;
        }
    }

    [RelayCommand]
    private async Task TogglePlayedAsync()
    {
        if (Item is null)
        {
            return;
        }

        bool target = !IsPlayed;
        IsPlayed = target;
        if (await RunAsync(() => session.Catalog.SetPlayedAsync(Item.ContentId, target)))
        {
            OnPropertyChanged(nameof(PlayLabel));
            OnPropertyChanged(nameof(CanResume));
            if (SelectedSeason is { } season)
            {
                await LoadEpisodesAsync(season);
            }
        }
        else
        {
            IsPlayed = !target;
        }
    }

    [RelayCommand]
    private async Task ToggleEpisodePlayedAsync(EpisodeRow? row)
    {
        if (row is not null && await RunAsync(() => session.Catalog.SetPlayedAsync(row.Episode.ContentId, !row.IsWatched)) && SelectedSeason is { } s)
        {
            await LoadEpisodesAsync(s);
        }
    }
}

public sealed class SeasonTab(Season season)
{
    public Season Season { get; } = season;

    public string Label => Season.SeasonNumber == 0 || Season.IsSpecials == true ? "Specials" : Season.Title;

    public string EpisodeCountLabel => Season.EpisodeCount == 1 ? "1 episode" : $"{Season.EpisodeCount} episodes";
}

public sealed class EpisodeRow(Episode episode, Uri? still, bool isNextUp)
{
    public Episode Episode { get; } = episode;

    public Uri? Still { get; } = still;

    public bool HasStill => Still is not null;

    public bool IsNextUp { get; } = isNextUp;

    public string Number => Episode.NumberLabel;

    public string Title => Episode.Title;

    public string? Overview => Episode.Overview;

    public string Meta => string.Join("  ·  ", new[] { Format.Runtime(Episode.Runtime), Episode.AirDate }.Where(s => !string.IsNullOrEmpty(s)));

    public double Progress => Episode.Progress ?? 0;

    public bool HasProgress => Progress > 0 && !IsWatched;

    public bool IsWatched => Episode.IsWatched;
}

public sealed class VersionChoice(FileVersion version)
{
    public FileVersion Version { get; } = version;

    public string Label => Version.Summary.Length > 0 ? Version.Summary : Version.FileName ?? Version.FileId;
}
