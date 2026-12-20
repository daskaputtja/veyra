using CommunityToolkit.Mvvm.ComponentModel;
using Veyra.Core.Http;
using Veyra.Core.Models;
using Veyra.Presentation.Services;

namespace Veyra.Presentation.ViewModels;

/// <summary>Busy/error plumbing shared by screens.</summary>
public abstract partial class ViewModelBase : ObservableObject
{
    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>Raised for unexpected failures so the app can write them to its log.</summary>
    public static event EventHandler<Exception>? ErrorLogged;

    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));

    /// <summary>Runs <paramref name="work"/> with busy state and turns failures into a readable message.</summary>
    protected async Task<bool> RunAsync(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            await work().ConfigureAwait(true);
            return true;
        }
        catch (SiloApiException ex)
        {
            ErrorMessage = ex.UserMessage;
        }
        catch (HttpRequestException)
        {
            ErrorMessage = "Couldn't reach the server. Check your connection.";
        }
        catch (TaskCanceledException)
        {
            ErrorMessage = "The server took too long to answer.";
        }
        catch (Veyra.Core.Servers.ServerConnectException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (System.Text.Json.JsonException ex)
        {
            ErrorLogged?.Invoke(this, ex);
            ErrorMessage = "The server sent data Veyra couldn't read. Check for a Veyra update. (" + ex.Path + ")";
        }
#pragma warning disable CA1031 // Screens must report every failure instead of failing silently.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            ErrorLogged?.Invoke(this, ex);
            ErrorMessage = "Something went wrong: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }

        return false;
    }
}

/// <summary>A poster or thumbnail card as screens show it.</summary>
public sealed partial class MediaCard : ObservableObject
{
    public MediaCard(CatalogItem item, AppSession session, bool landscape = false)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(session);
        Item = item;
        IsLandscape = landscape;
        Title = item.IsEpisode && item.SeriesTitle is { } series ? series : item.Title;
        Subtitle = item.IsEpisode
            ? string.Join(" · ", new[] { item.EpisodeLabel, item.Title }.Where(s => !string.IsNullOrEmpty(s)))
            : item.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        Poster = session.Image(item.PosterUrl ?? item.SeriesPosterUrl ?? item.SeasonPosterUrl);
        Backdrop = session.Image(item.BackdropUrl ?? item.SeriesBackdropUrl);
        Logo = session.Image(item.LogoUrl);
        Image = landscape ? Backdrop ?? Poster : Poster ?? Backdrop;
        Progress = item.Progress ?? 0;
        IsPlayed = item.UserState?.Played == true;
        UnplayedCount = item.UserState?.UnplayedCount is > 0 and var n ? n : null;
        Initials = string.IsNullOrEmpty(Title) ? "?" : Title[..1].ToUpperInvariant();
    }

    public CatalogItem Item { get; }

    public string ContentId => Item.ContentId;

    public string Title { get; }

    public string Subtitle { get; }

    public Uri? Image { get; }

    public Uri? Poster { get; }

    public Uri? Backdrop { get; }

    public Uri? Logo { get; }

    public bool IsLandscape { get; }

    /// <summary>0..1, 0 when not started.</summary>
    public double Progress { get; }

    public bool HasProgress => Progress > 0 && !IsPlayed;

    public bool IsPlayed { get; }

    public int? UnplayedCount { get; }

    public bool HasUnplayedCount => UnplayedCount is not null;

    /// <summary>Shown when there is no artwork.</summary>
    public string Initials { get; }

    public bool HasImage => Image is not null;

    public string AccessibleName => string.IsNullOrEmpty(Subtitle) ? Title : $"{Title}, {Subtitle}";
}

/// <summary>A titled horizontal row of cards on Home or a library landing.</summary>
public sealed class MediaRow(string id, string title, IReadOnlyList<MediaCard> cards, bool landscape, bool hasMore, string? libraryId)
{
    public string Id { get; } = id;

    public string Title { get; } = title;

    public IReadOnlyList<MediaCard> Cards { get; } = cards;

    public bool IsLandscape { get; } = landscape;

    public bool HasMore { get; } = hasMore;

    public string? LibraryId { get; } = libraryId;

    public static MediaRow From(RecommendationRow row, AppSession session)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new MediaRow(row.Key ?? row.Title, row.Title, row.Items.Select(i => new MediaCard(i, session)).ToList(), false, false, null);
    }

    public static MediaRow From(Section section, AppSession session)
    {
        ArgumentNullException.ThrowIfNull(section);
        bool landscape = section.SectionType is "continue_watching" or "next_up";
        return new MediaRow(section.Id, section.Title,
            section.Items.Select(i => new MediaCard(i, session, landscape)).ToList(), landscape, section.HasMore, section.LibraryId);
    }
}

/// <summary>A collection tile (poster, title, count).</summary>
public sealed class CollectionCard(LibraryCollectionCard card, string? libraryId, AppSession session)
{
    public string Id { get; } = card.Id;

    public string Title { get; } = card.Title;

    public string? LibraryId { get; } = libraryId;

    public Uri? Image { get; } = session.Image(card.PosterUrl);

    public bool HasImage => Image is not null;

    public string CountLabel { get; } = card.ItemCount == 1 ? "1 title" : $"{card.ItemCount} titles";

    public string Initials { get; } = string.IsNullOrEmpty(card.Title) ? "?" : card.Title[..1].ToUpperInvariant();
}

/// <summary>A titled group of collection tiles.</summary>
public sealed class CollectionGroup(string? name, IReadOnlyList<CollectionCard> cards)
{
    public string Name { get; } = name ?? "Collections";

    public IReadOnlyList<CollectionCard> Cards { get; } = cards;
}

public static class Format
{
    public static string Duration(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0)
        {
            seconds = 0;
        }

        var t = TimeSpan.FromSeconds(Math.Floor(seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture)
                                 : t.ToString(@"m\:ss", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>"2h 14m" / "48m".</summary>
    public static string Runtime(int? minutes) => minutes switch
    {
        null or <= 0 => string.Empty,
        < 60 => $"{minutes}m",
        _ => $"{minutes / 60}h {minutes % 60:00}m",
    };

    public static string Remaining(double position, double duration)
    {
        double left = Math.Max(0, duration - position);
        var t = TimeSpan.FromSeconds(left);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m left" : $"{Math.Max(1, (int)Math.Ceiling(t.TotalMinutes))}m left";
    }
}
