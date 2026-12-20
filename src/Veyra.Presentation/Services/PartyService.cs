using Veyra.Core.Http;
using Veyra.Core.Playback;
using Veyra.Core.WatchParty;

namespace Veyra.Presentation.Services;

/// <summary>
/// The app's current Watch Party, if any. Opens the player for everyone when the room starts a title
/// and keeps the party alive while you browse.
/// </summary>
public sealed class PartyService(AppSession session, INavigator navigator, IUiDispatcher ui)
{
    private WatchPartyApi? _api;
    private long _openedRevision = -1;

    public WatchPartySession? Current { get; private set; }

    public bool InParty => Current is not null;

    /// <summary>Raised on the UI thread whenever the room or connection changes.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised on the UI thread with a short notice ("Sam joined", "The party has ended").</summary>
    public event EventHandler<string>? Notice;

    public WatchPartyApi Api => _api ??= new WatchPartyApi(session.Client, session.Playback);

    public Task<WatchPartyAvailability> GetAvailabilityAsync() => Api.GetAvailabilityAsync();

    public async Task CreateAsync()
    {
        await LeaveAsync().ConfigureAwait(true);
        Use(await WatchPartySession.CreateAsync(Api).ConfigureAwait(true));
    }

    public async Task JoinAsync(string codeOrLink)
    {
        await LeaveAsync().ConfigureAwait(true);
        Use(await WatchPartySession.JoinAsync(Api, codeOrLink).ConfigureAwait(true));
    }

    /// <summary>Host: put a title up in the lobby (series resolve to the episode to play).</summary>
    public Task StageAsync(string contentId, string? fileId = null, string? libraryId = null) =>
        Current?.StageAsync(contentId, fileId, libraryId) ?? Task.CompletedTask;

    public async Task LeaveAsync()
    {
        if (Current is { } party)
        {
            Current = null;
            _openedRevision = -1;
            await party.LeaveAsync().ConfigureAwait(true);
            await party.DisposeAsync().ConfigureAwait(true);
            ui.Post(() => Changed?.Invoke(this, EventArgs.Empty));
        }
    }

    public async Task EndAsync()
    {
        if (Current is { } party)
        {
            try
            {
                await party.EndAsync().ConfigureAwait(true);
            }
            catch (SiloApiException)
            {
            }

            await LeaveAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Re-open the room's player (e.g. after closing it while the party plays on).</summary>
    public void OpenPlayer()
    {
        if (Current?.Room is { IsPlaying: true, SelectedContentId: { } content } room)
        {
            _openedRevision = room.SelectionRevision;
            navigator.Navigate(new PlayerRoute(new PlayRequest(content) { FileId = room.SelectedFileId }, Party: true));
        }
    }

    private void Use(WatchPartySession party)
    {
        Current = party;
        party.SnapshotChanged += (_, room) => ui.Post(() =>
        {
            Changed?.Invoke(this, EventArgs.Empty);
            // Only the room's phase opens the player, once per title.
            if (room.IsPlaying && room.SelectionRevision != _openedRevision && ReferenceEquals(Current, party))
            {
                OpenPlayer();
            }
        });
        party.ConnectionChanged += (_, _) => ui.Post(() => Changed?.Invoke(this, EventArgs.Empty));
        party.Activity += (_, a) => ui.Post(() => Notice?.Invoke(this, a.Text));
        party.ServerError += (_, m) => ui.Post(() => Notice?.Invoke(this, m));
        party.Ended += (_, reason) => ui.Post(() =>
        {
            if (!ReferenceEquals(Current, party))
            {
                return;
            }

            Current = null;
            _openedRevision = -1;
            Notice?.Invoke(this, reason switch
            {
                PartyEndReason.Closed => "The Watch Party has ended.",
                PartyEndReason.Replaced => "You joined this Watch Party on another device.",
                PartyEndReason.ConnectionLost => "Lost the connection to the Watch Party.",
                PartyEndReason.Refused => "The Watch Party isn't available any more.",
                _ => "You left the Watch Party.",
            });
            Changed?.Invoke(this, EventArgs.Empty);
        });
        ui.Post(() => Changed?.Invoke(this, EventArgs.Empty));
    }
}
