using Veyra.Core.Http;
using Veyra.Core.Playback;
using Veyra.Presentation.Services;

namespace Veyra.Presentation.ViewModels;

/// <summary>The actions of a card's ⋮ menu. Each returns a message to show when it fails, else null.</summary>
public sealed class CardActions(AppSession session, INavigator navigator)
{
    public bool CanRefreshMetadata => session.Account?.IsAdmin == true || session.Account?.Permissions?.Contains("metadata_curation") == true;

    public void Play(MediaCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        navigator.Navigate(new PlayerRoute(new PlayRequest(card.Item.PlayContentId ?? card.ContentId)
        {
            BandwidthCapKbps = session.Preferences.MaxBitrateKbps,
        }));
    }

    public void Open(MediaCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        navigator.Navigate(new DetailRoute(card.ContentId));
    }

    public void ViewHistory(MediaCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        string id = card.Item.IsEpisode && card.Item.SeriesId is { } series ? series : card.ContentId;
        navigator.Navigate(new HistoryRoute(id, card.Title));
    }

    public Task<string?> SetWatchedAsync(MediaCard card) =>
        Try(() => session.Catalog.SetPlayedAsync(card.ContentId, !card.IsPlayed));

    public Task<string?> RefreshMetadataAsync(MediaCard card) =>
        Try(() => session.Personal.RefreshMetadataAsync(card.Item.IsEpisode && card.Item.SeriesId is { } s ? s : card.ContentId, null));

    public Task<string?> RemoveFromContinueWatchingAsync(MediaCard card) =>
        Try(() => session.Catalog.DismissFromContinueWatchingAsync(card.Item));

    public Task<string?> SetWatchlistAsync(MediaCard card, bool add) =>
        Try(() => session.Catalog.SetWatchlistAsync(card.ContentId, add));

    public Task<string?> SetFavoriteAsync(MediaCard card, bool add) =>
        Try(() => session.Catalog.SetFavoriteAsync(card.ContentId, add));

    private static async Task<string?> Try(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(true);
            return null;
        }
        catch (SiloApiException ex)
        {
            return ex.UserMessage;
        }
        catch (HttpRequestException)
        {
            return "Couldn't reach the server.";
        }
    }
}
