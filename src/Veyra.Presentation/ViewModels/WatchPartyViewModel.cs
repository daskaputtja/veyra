using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Veyra.Core.Models;
using Veyra.Core.WatchParty;
using Veyra.Presentation.Services;

namespace Veyra.Presentation.ViewModels;

public sealed class PartyMemberRow(RoomMember member)
{
    public string Name { get; } = member.DisplayName + (member.IsSelf ? " (you)" : string.Empty);

    public string Initial { get; } = string.IsNullOrEmpty(member.DisplayName) ? "?" : member.DisplayName[..1].ToUpperInvariant();

    public string Status { get; } = !member.Connected ? "Away"
        : member.IsHost ? "Host"
        : member.IsBuffering == true ? "Buffering"
        : member.LobbyReady ? "Ready"
        : "Here";

    public bool IsConnected { get; } = member.Connected;

    public double Opacity => IsConnected ? 1 : 0.45;
}

/// <summary>The Watch Party page: start or join a party, then the lobby and host controls.</summary>
public sealed partial class WatchPartyViewModel : ViewModelBase, IDisposable
{
    private readonly PartyService _party;
    private readonly AppSession _session;
    private readonly INavigator _navigator;
    private string? _stagedFor;

    public WatchPartyViewModel(PartyService party, AppSession session, INavigator navigator)
    {
        _party = party ?? throw new ArgumentNullException(nameof(party));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _navigator = navigator ?? throw new ArgumentNullException(nameof(navigator));
        _party.Changed += OnChanged;
        _party.Notice += OnNotice;
        Refresh();
    }

    public ObservableCollection<PartyMemberRow> Members { get; } = [];

    [ObservableProperty]
    public partial bool IsAvailable { get; set; } = true;

    [ObservableProperty]
    public partial string? UnavailableReason { get; set; }

    [ObservableProperty]
    public partial string JoinText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool InParty { get; set; }

    [ObservableProperty]
    public partial bool IsHost { get; set; }

    [ObservableProperty]
    public partial string Code { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? InviteLink { get; set; }

    [ObservableProperty]
    public partial string PhaseLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsLobby { get; set; }

    [ObservableProperty]
    public partial bool IsPlaying { get; set; }

    [ObservableProperty]
    public partial string? StagedTitle { get; set; }

    [ObservableProperty]
    public partial Uri? StagedImage { get; set; }

    [ObservableProperty]
    public partial bool CanStart { get; set; }

    [ObservableProperty]
    public partial bool Everyone { get; set; }

    [ObservableProperty]
    public partial bool LobbyReady { get; set; }

    [ObservableProperty]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    public partial bool HostAway { get; set; }

    [ObservableProperty]
    public partial string? Notice { get; set; }

    public bool NotInParty => !InParty;

    public bool CanReady => InParty && !IsHost && IsLobby;
    public bool CanReturnToLobby => IsHost && IsPlaying;

    public bool HasStaged => StagedTitle is not null;

    partial void OnInPartyChanged(bool value) => OnPropertyChanged(nameof(NotInParty));

    partial void OnStagedTitleChanged(string? value) => OnPropertyChanged(nameof(HasStaged));

    partial void OnEveryoneChanged(bool value)
    {
        if (_party.Current is { } p && p.Room.IsHost && (p.Room.GuestControlPolicy == "guest_play_pause" && p.Room.GuestsCanSeek) != value)
        {
            _ = RunAsync(() => p.SetEveryoneCanControlAsync(value));
        }
    }

    partial void OnLobbyReadyChanged(bool value)
    {
        if (_party.Current is { } p && p.Room.Self?.LobbyReady != value)
        {
            _ = p.SetLobbyReadyAsync(value);
        }
    }

    public async Task LoadAsync()
    {
        if (InParty)
        {
            return;
        }

        await RunAsync(async () =>
        {
            WatchPartyAvailability availability = await _party.GetAvailabilityAsync();
            IsAvailable = availability.Available;
            UnavailableReason = availability.Reason;
        });
    }

    [RelayCommand]
    private async Task CreateAsync() => await RunAsync(() => _party.CreateAsync());

    [RelayCommand]
    private async Task JoinAsync()
    {
        if (string.IsNullOrWhiteSpace(JoinText))
        {
            ErrorMessage = "Enter the party code or paste the invite link.";
            return;
        }

        if (await RunAsync(() => _party.JoinAsync(JoinText)))
        {
            JoinText = string.Empty;
        }
    }

    [RelayCommand]
    private Task StartAsync() => _party.Current is { } p ? RunAsync(() => p.StartPlaybackAsync()) : Task.CompletedTask;

    [RelayCommand]
    private Task ReturnToLobbyAsync() => _party.Current is { } p ? RunAsync(() => p.ReturnToLobbyAsync()) : Task.CompletedTask;

    [RelayCommand]
    private async Task EndAsync() => await RunAsync(() => _party.EndAsync());

    [RelayCommand]
    private async Task LeaveAsync() => await RunAsync(() => _party.LeaveAsync());

    [RelayCommand]
    private void OpenPlayer() => _party.OpenPlayer();

    /// <summary>Host: go and choose something; the title page offers "Watch together".</summary>
    [RelayCommand]
    private void PickTitle() => _navigator.Navigate(new HomeRoute());

    public void Dispose()
    {
        _party.Changed -= OnChanged;
        _party.Notice -= OnNotice;
    }

    private void OnNotice(object? sender, string text) => Notice = text;

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        WatchPartySession? party = _party.Current;
        InParty = party is not null;
        if (party is null)
        {
            Members.Clear();
            StagedTitle = null;
            StagedImage = null;
            _stagedFor = null;
            return;
        }

        RoomSnapshot room = party.Room;
        IsHost = room.IsHost;
        IsConnected = party.IsConnected;
        Code = room.Code.Length == 8 ? $"{room.Code[..4]} {room.Code[4..]}" : room.Code;
        InviteLink = party.InviteLink?.AbsoluteUri;
        IsLobby = room.IsLobby;
        IsPlaying = room.IsPlaying;
        HostAway = !room.HostConnected && !room.IsHost;
        PhaseLabel = room.IsPlaying ? "Watching together" : room.SelectedContentId is null ? "In the lobby. The host picks what to watch." : "In the lobby, ready to start";
        CanStart = room.IsHost && room.IsLobby && room.SelectedContentId is not null;
        Everyone = room.GuestControlPolicy == "guest_play_pause" && room.GuestsCanSeek;
        LobbyReady = room.Self?.LobbyReady == true;
        OnPropertyChanged(nameof(CanReady));
        OnPropertyChanged(nameof(CanReturnToLobby));
        Members.Clear();
        foreach (RoomMember m in room.Members.OrderByDescending(m => m.IsHost).ThenBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            Members.Add(new PartyMemberRow(m));
        }

        if (room.SelectedContentId != _stagedFor)
        {
            _stagedFor = room.SelectedContentId;
            _ = LoadStagedAsync(room.SelectedContentId);
        }
    }

    private async Task LoadStagedAsync(string? contentId)
    {
        if (contentId is null)
        {
            StagedTitle = null;
            StagedImage = null;
            return;
        }

        try
        {
            CatalogItemDetail item = await _session.Catalog.GetItemAsync(contentId);
            StagedTitle = item.IsEpisode && item.SeriesTitle is { } series ? $"{series} · S{item.SeasonNumber} E{item.EpisodeNumber} · {item.Title}" : item.Title;
            StagedImage = _session.Image(item.BackdropUrl ?? item.PosterUrl);
        }
        catch (Veyra.Core.Http.SiloApiException)
        {
            StagedTitle = "Selected title";
        }
    }
}
