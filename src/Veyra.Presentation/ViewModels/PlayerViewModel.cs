using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Veyra.Core.Http;
using Veyra.Core.Models;
using Veyra.Core.Playback;
using Veyra.Core.WatchParty;
using Veyra.Mpv;
using Veyra.Presentation.Playback;
using Veyra.Presentation.Services;

namespace Veyra.Presentation.ViewModels;

/// <summary>One choice in a player menu (audio, subtitles, quality, speed).</summary>
public sealed partial class TrackOption(string label, object? value, string? detail = null) : ObservableObject
{
    public string Label { get; } = label;

    public string? Detail { get; } = detail;

    public object? Value { get; } = value;

    /// <summary>Sub-menu this option belongs in ("Commentary"), or null for the top level.</summary>
    public string? Group { get; init; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

public sealed record ChapterMark(string Title, double Start, double Fraction);

/// <summary>The player screen: wraps <see cref="PlaybackController"/> with everything the controls show.</summary>
public sealed partial class PlayerViewModel : ViewModelBase, IAsyncDisposable
{
    private readonly AppSession _session;
    private readonly INavigator _navigator;
    private readonly IUiDispatcher _ui;
    private readonly IDeviceInfo _device;
    private PlaybackController? _controller;
    private MpvVideoEngine? _engine;
    private MarkerTracker? _markers;
    private WatchTrickplay? _trickplay;
    private Episode? _nextEpisode;
    private double _upNextAt = double.MaxValue;
    private CancellationTokenSource? _countdown;
    private int _autoAdvances;
    private long _lastUiTick;
    private bool _upNextShown;
    private RoomPlaybackBinding? _party;

    public PlayerViewModel(AppSession session, INavigator navigator, IUiDispatcher ui, IDeviceInfo device)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _navigator = navigator ?? throw new ArgumentNullException(nameof(navigator));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _device = device ?? throw new ArgumentNullException(nameof(device));
        Volume = session.Preferences.PlayerVolume;
    }

    public ObservableCollection<TrackOption> AudioOptions { get; } = [];

    public ObservableCollection<TrackOption> SubtitleOptions { get; } = [];

    public ObservableCollection<TrackOption> QualityOptions { get; } = [];

    public ObservableCollection<TrackOption> SpeedOptions { get; } =
        [.. new[] { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0 }.Select(s => new TrackOption(s == 1 ? "Normal" : $"{s.ToString(CultureInfo.InvariantCulture)}×", s) { IsSelected = s == 1 })];

    public ObservableCollection<ChapterMark> Chapters { get; } = [];

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Subtitle { get; set; } = string.Empty;

    /// <summary>Poster (or backdrop) for the Windows media overlay.</summary>
    [ObservableProperty]
    public partial Uri? ArtworkUri { get; set; }

    [ObservableProperty]
    public partial double Position { get; set; }

    [ObservableProperty]
    public partial double Duration { get; set; }

    [ObservableProperty]
    public partial bool IsPaused { get; set; }

    [ObservableProperty]
    public partial bool IsBuffering { get; set; } = true;

    [ObservableProperty]
    public partial double Volume { get; set; }

    [ObservableProperty]
    public partial bool IsMuted { get; set; }

    [ObservableProperty]
    public partial SkipPrompt? Skip { get; set; }

    [ObservableProperty]
    public partial string? SkipToast { get; set; }

    [ObservableProperty]
    public partial EpisodeRow? UpNext { get; set; }

    [ObservableProperty]
    public partial int UpNextCountdown { get; set; }

    [ObservableProperty]
    public partial bool IsUpNextCountingDown { get; set; }

    [ObservableProperty]
    public partial string DeliveryLabel { get; set; } = string.Empty;

    /// <summary>Short-lived on-screen message ("Subtitle delay +0.2 s").</summary>
    [ObservableProperty]
    public partial string? Toast { get; set; }

    public SubtitleStyle SubtitleStyle => _session.Preferences.Subtitles;

    /// <summary>Which style options affect the subtitles playing now.</summary>
    [ObservableProperty]
    public partial SubtitleStyleSupport SubtitleStyleSupport { get; set; } = SubtitleStyleSupport.All;

    public double SubtitleOffset => _engine?.SubtitleOffset ?? 0;

    public double AudioOffset => _engine?.AudioOffset ?? 0;

    /// <summary>Changes and saves the subtitle style, applying it to the picture immediately.</summary>
    public void SetSubtitleStyle(SubtitleStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        _session.SavePreferences(_session.Preferences with { Subtitles = style });
        ApplySubtitleStyle(style);
        OnPropertyChanged(nameof(SubtitleStyle));
    }

    public void AdjustSubtitleOffset(double deltaSeconds)
    {
        if (_engine is null)
        {
            return;
        }

        _engine.SubtitleOffset = deltaSeconds == 0 ? 0 : _engine.SubtitleOffset + deltaSeconds;
        ShowToast($"Subtitle delay {_engine.SubtitleOffset:+0.0;-0.0;0.0} s");
        OnPropertyChanged(nameof(SubtitleOffset));
    }

    public void AdjustAudioOffset(double deltaSeconds)
    {
        if (_engine is null)
        {
            return;
        }

        _engine.AudioOffset = deltaSeconds == 0 ? 0 : _engine.AudioOffset + deltaSeconds;
        ShowToast($"Audio delay {_engine.AudioOffset:+0.0;-0.0;0.0} s");
        OnPropertyChanged(nameof(AudioOffset));
    }

    private void ApplySubtitleStyle(SubtitleStyle style)
    {
        if (_engine is null)
        {
            return;
        }

        IReadOnlyList<string> skipped = _engine.Apply(style.ToMpvProperties());
        if (skipped.Count > 0)
        {
            StyleSkipped?.Invoke(this, string.Join(", ", skipped));
        }
    }

    /// <summary>Raised when this mpv build lacks some subtitle style properties (for the log).</summary>
    public event EventHandler<string>? StyleSkipped;

    private CancellationTokenSource? _toastTimer;

    private async void ShowToast(string text)
    {
        _toastTimer?.Cancel();
        var cts = new CancellationTokenSource();
        _toastTimer = cts;
        Toast = text;
        try
        {
            await Task.Delay(1800, cts.Token).ConfigureAwait(true);
            Toast = null;
        }
        catch (TaskCanceledException)
        {
        }
    }

    [ObservableProperty]
    public partial string StreamInfo { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Warning { get; set; }

    [ObservableProperty]
    public partial bool IsInfoVisible { get; set; }

    public string PositionText => Format.Duration(Position);

    public string DurationText => Format.Duration(Duration);

    public string RemainingText => "-" + Format.Duration(Math.Max(0, Duration - Position));

    public double ProgressFraction => Duration > 0 ? Math.Clamp(Position / Duration, 0, 1) : 0;

    public bool HasSkip => Skip is { Automatic: false };

    public bool HasUpNext => UpNext is not null;

    public bool HasSubtitleOptions => SubtitleOptions.Count > 1;

    public bool HasAudioOptions => AudioOptions.Count > 1;

    public bool HasQualityOptions => QualityOptions.Count > 1;

    public bool HasTrickplay => _trickplay is not null;

    /// <summary>Raised when the view should close the player.</summary>
    public event EventHandler? CloseRequested;

    partial void OnPositionChanged(double value)
    {
        OnPropertyChanged(nameof(PositionText));
        OnPropertyChanged(nameof(RemainingText));
        OnPropertyChanged(nameof(ProgressFraction));
    }

    partial void OnDurationChanged(double value)
    {
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(RemainingText));
    }

    partial void OnSkipChanged(SkipPrompt? value) => OnPropertyChanged(nameof(HasSkip));

    partial void OnUpNextChanged(EpisodeRow? value) => OnPropertyChanged(nameof(HasUpNext));

    partial void OnVolumeChanged(double value)
    {
        TryEngine(e => e.Player.SetProperty("volume", Math.Clamp(value, 0, 130)));
        _session.SavePreferences(_session.Preferences with { PlayerVolume = Math.Clamp(value, 0, 130) });
    }

    partial void OnIsMutedChanged(bool value) => TryEngine(e => e.Player.SetProperty("mute", value));

    /// <summary>Runs an mpv call unless the player is already shutting down.</summary>
    private void TryEngine(Action<MpvVideoEngine> action)
    {
        if (_engine is not { } engine)
        {
            return;
        }

        try
        {
            action(engine);
        }
        catch (ObjectDisposedException)
        {
        }
        catch (MpvException)
        {
        }
    }

    /// <summary>Creates mpv options for this PC's preferences; the view adds the window handle.</summary>
    public MpvPlayerOptions CreatePlayerOptions(long? windowHandle)
    {
        LocalPreferences prefs = _session.Preferences;
        var options = new MpvPlayerOptions
        {
            WindowHandle = windowHandle,
            VideoOutput = "gpu-next",
            AudioOutput = "wasapi",
            HardwareDecoding = prefs.HardwareDecoding ? "auto-safe" : "no",
            LogLevel = "info",
        };
        options.Extra["gpu-api"] = "d3d11";
        options.Extra["target-colorspace-hint"] = "yes";
        options.Extra["tone-mapping"] = "auto";
        options.Extra["volume"] = prefs.PlayerVolume.ToString("0", CultureInfo.InvariantCulture);
        options.Extra["volume-max"] = "130";
        options.Extra["audio-pitch-correction"] = "yes";
        options.Extra["screenshot-directory"] = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (prefs.AudioPassthrough)
        {
            options.Extra["audio-spdif"] = "ac3,eac3,dts,dts-hd,truehd";
        }

        if (prefs.ExclusiveAudio)
        {
            options.Extra["audio-exclusive"] = "yes";
        }

        return options;
    }

    /// <summary>Sets the display up for each video (HDR, refresh rate); null where the platform can't. Set before starting.</summary>
    public DisplayMatcher? Display { get; set; }

    /// <summary>Puts back any display change the player made. Safe to call more than once.</summary>
    public void RestoreDisplay() => Display?.Restore();

    /// <summary>True while this player follows a Watch Party room.</summary>
    [ObservableProperty]
    public partial bool IsParty { get; set; }

    /// <summary>In a party, whether this member may play/pause and seek for everyone.</summary>
    public bool CanControl => _party?.CanControl ?? true;

    public bool CanSeekNow => _party?.CanSeek ?? true;

    /// <summary>Starts playback in the given mpv instance.</summary>
    public async Task StartAsync(MpvPlayer player, PlayRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Attach(player);
        await PlayAsync(request);
    }

    /// <summary>Plays the Watch Party room's title, in sync with everyone.</summary>
    public async Task StartPartyAsync(MpvPlayer player, WatchPartySession room)
    {
        ArgumentNullException.ThrowIfNull(room);
        Attach(player);
        IsParty = true;
        _party = new RoomPlaybackBinding(room, _controller!, _engine!);
        _party.LeftPlayback += (_, _) => _ui.Post(() => CloseRequested?.Invoke(this, EventArgs.Empty));
        room.SnapshotChanged += (_, _) => _ui.Post(() =>
        {
            OnPropertyChanged(nameof(CanControl));
            OnPropertyChanged(nameof(CanSeekNow));
        });
        IsBuffering = true;
        await _party.StartAsync();
        AfterStart();
    }

    private void Attach(MpvPlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        _engine = new MpvVideoEngine(player);
        _engine.PositionChanged += OnEnginePosition;
        _engine.BufferingChanged += (_, b) => _ui.Post(() => IsBuffering = b);
        _engine.PausedChanged += (_, p) => _ui.Post(() => IsPaused = p);
        _engine.Started += (_, _) => _ui.Post(() => IsBuffering = false);

        ApplySubtitleStyle(_session.Preferences.Subtitles);
        _controller = new PlaybackController(_session.Playback, _engine, _device.Current, _device.CacheDirectory);
        if (Display is { } display)
        {
            _controller.BeforeLoad = display.PrepareAsync;
        }

        _controller.PlanChanged += (_, plan) => _ui.Post(() => OnPlanChanged(plan));
        _controller.FatalError += (_, message) => _ui.Post(() => ErrorMessage = message);
        _controller.Ended += (_, _) => _ui.Post(OnEnded);
    }

    private async Task PlayAsync(PlayRequest request)
    {
        if (_controller is null)
        {
            return;
        }

        IsBuffering = true;
        UpNext = null;
        Skip = null;
        _upNextShown = false;
        _nextEpisode = null;
        _trickplay = null;
        await _controller.StartAsync(request);
        AfterStart();
    }

    /// <summary>Fills titles, tracks, chapters and markers once the controller has the watch details.</summary>
    private void AfterStart()
    {
        if (_controller?.Watch is not { } watch || _controller.Version is not { } version)
        {
            return;
        }

        Title = watch.Title;
        Subtitle = watch.IsEpisode && watch.SeriesTitle is { } series
            ? $"{series}  ·  S{watch.SeasonNumber} E{watch.EpisodeNumber}"
            : watch.Year?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        Duration = _controller.Duration;
        ArtworkUri = _session.Image(watch.PosterUrl) ?? _session.Image(watch.BackdropUrl);

        AudioOptions.Clear();
        for (int i = 0; i < version.AudioTracks.Count; i++)
        {
            AudioOptions.Add(new TrackOption(version.AudioTracks[i].DisplayName, i));
        }

        OnPropertyChanged(nameof(HasAudioOptions));
        Chapters.Clear();
        foreach (WatchChapter c in version.Chapters.Where(c => c.StartSeconds > 0))
        {
            Chapters.Add(new ChapterMark(c.Title, c.StartSeconds, Duration > 0 ? c.StartSeconds / Duration : 0));
        }

        LocalPreferences prefs = _session.Preferences;
        _markers = new MarkerTracker(
            version.AllMarkers(),
            MarkerTracker.ParseMode(prefs.IntroSkipMode),
            MarkerTracker.ParseMode(prefs.CreditsSkipMode),
            MarkerTracker.ParseMode(prefs.RecapSkipMode));
        _upNextAt = NextEpisodeResolver.PromptAt(Duration, _markers.FinalCreditsStart());
        if (!IsParty)
        {
            _ = LoadNextEpisodeAsync(watch);
        }

        _ = LoadTrickplayAsync(watch, version);
    }

    private void OnPlanChanged(PlaybackPlan plan)
    {
        if (_controller is null)
        {
            return;
        }

        Duration = _controller.Duration;
        DeliveryLabel = plan.DeliveryLabel;
        Warning = plan.DegradationWarnings.Count > 0 ? plan.DegradationWarnings[0].Message : null;
        PlaybackSource? s = plan.Source;
        StreamInfo = s is null ? plan.DeliveryLabel : string.Join("  ·  ", new[]
        {
            plan.DeliveryLabel,
            s.Width is { } w && s.Height is { } h ? $"{w}×{h}" : null,
            s.VideoCodec?.ToUpperInvariant(),
            s.DynamicRange is { } dr && dr != "sdr" ? dr.ToUpperInvariant() : null,
            s.AudioCodec is { } codec ? $"{codec.ToUpperInvariant()} {s.AudioLayout ?? (s.AudioChannels is { } ch ? $"{ch}ch" : string.Empty)}".Trim() : null,
            s.BitrateKbps is { } kbps ? $"{kbps / 1000.0:0.#} Mbps" : null,
        }.Where(p => !string.IsNullOrEmpty(p)));
        if (plan.DecisionReason is { Length: > 0 } reason)
        {
            StreamInfo += "  ·  " + reason;
        }

        if (IsInfoVisible)
        {
            RefreshInfo();
        }

        foreach (TrackOption a in AudioOptions)
        {
            a.IsSelected = a.Value is int ordinal && ordinal == (_controller.SelectedAudioOrdinal ?? DefaultAudioOrdinal());
        }

        SubtitleOptions.Clear();
        var off = new TrackOption("Off", null) { IsSelected = plan.Subtitle.Mode == "off" };
        SubtitleOptions.Add(off);
        SubtitleInventoryItemV3? playing = null;
        // Commentary tracks go last, in their own group, so the language list stays readable.
        foreach (SubtitleInventoryItemV3 row in plan.Subtitle.Inventory
            .Where(r => r.Unplayable != true)
            .OrderBy(r => SubtitleTrackText.IsCommentary(r.Label)))
        {
            bool selected = plan.Subtitle.Mode != "off" && row.TrackId == plan.Subtitle.TrackId;
            playing = selected ? row : playing;
            SubtitleOptions.Add(new TrackOption(row.DisplayName, row, SubtitleTrackText.FormatName(row.Codec))
            {
                IsSelected = selected,
                Group = SubtitleTrackText.IsCommentary(row.Label) ? "Commentary" : null,
            });
        }

        SubtitleStyleSupport = SubtitleStyleSupport.For(plan.Subtitle.Mode, playing, _session.Preferences.Subtitles.OverrideStyled);

        OnPropertyChanged(nameof(HasSubtitleOptions));
        QualityOptions.Clear();
        QualityOptions.Add(new TrackOption("Auto", "auto", plan.IsDirect ? "Original" : null) { IsSelected = _controller.QualityPreference == "auto" });
        foreach (AvailableQualityV3 q in plan.AvailableQualities)
        {
            QualityOptions.Add(new TrackOption(q.DisplayName ?? q.Label, q.Label,
                q.BitrateKbps is { } b ? $"{b / 1000.0:0.#} Mbps" : null)
            {
                IsSelected = _controller.QualityPreference == q.Label,
            });
        }

        OnPropertyChanged(nameof(HasQualityOptions));
    }

    private int DefaultAudioOrdinal()
    {
        IReadOnlyList<WatchAudioTrack> tracks = _controller?.Version?.AudioTracks ?? [];
        for (int i = 0; i < tracks.Count; i++)
        {
            if (tracks[i].Default)
            {
                return i;
            }
        }

        return 0;
    }

    private void OnEnginePosition(object? sender, double playerSeconds)
    {
        long now = Environment.TickCount64;
        if (now - _lastUiTick < 200)
        {
            return;
        }

        _lastUiTick = now;
        _ui.Post(() =>
        {
            if (_controller is null)
            {
                return;
            }

            if (IsInfoVisible && Environment.TickCount64 - _lastInfoTick >= 1000)
            {
                RefreshInfo();
            }

            double source = _controller.SourcePosition;
            if (!_isScrubbing)
            {
                Position = source;
            }

            EvaluateMarkers(source);
            if (!_upNextShown && _nextEpisode is not null && source >= _upNextAt && Duration > 60)
            {
                _upNextShown = true;
                ShowUpNext();
            }
        });
    }

    private void EvaluateMarkers(double source)
    {
        SkipPrompt? prompt = _markers?.Evaluate(source);
        if (prompt is { Automatic: true })
        {
            _ = _party is not null ? _party.RequestSeekAsync(prompt.SkipTo, prompt.Kind == "recap" ? "skip_recap" : "skip_intro") : _controller!.SeekAsync(prompt.SkipTo);
            SkipToast = prompt.Label;
            _ = HideToastAsync();
            Skip = null;
            return;
        }

        Skip = prompt;
    }

    private async Task HideToastAsync()
    {
        await Task.Delay(3000).ConfigureAwait(true);
        SkipToast = null;
    }

    private bool _isScrubbing;

    /// <summary>The view calls this while the user drags the seek bar.</summary>
    public void BeginScrub() => _isScrubbing = true;

    public async Task EndScrubAsync(double sourceSeconds)
    {
        _isScrubbing = false;
        Position = sourceSeconds;
        await SeekSourceAsync(sourceSeconds);
    }

    /// <summary>The seek-preview frame for a position, as (sheet URI, crop rectangle), or null.</summary>
    public (Uri Sheet, TrickplayTile Tile)? PreviewAt(double sourceSeconds)
    {
        if (_trickplay?.TileAt(sourceSeconds) is not { } tile || _session.Image(tile.SheetUrl) is not { } uri)
        {
            return null;
        }

        return (uri, tile);
    }

    public string ChapterAt(double sourceSeconds) =>
        Chapters.LastOrDefault(c => c.Start <= sourceSeconds)?.Title ?? string.Empty;

    [RelayCommand]
    private void TogglePause()
    {
        if (_party is not null)
        {
            _ = _party.RequestPlayPauseAsync();
            return;
        }

        _controller?.TogglePause();
    }

    private Task SeekSourceAsync(double sourceSeconds) =>
        _party is not null ? _party.RequestSeekAsync(Math.Max(0, sourceSeconds))
        : _controller?.SeekAsync(sourceSeconds) ?? Task.CompletedTask;

    [RelayCommand]
    private Task SeekBackAsync() => SeekByAsync(-_session.Preferences.SeekStepSeconds);

    [RelayCommand]
    private Task SeekForwardAsync() => SeekByAsync(_session.Preferences.SeekStepSeconds * 3);

    public Task SeekByAsync(double seconds) => SeekSourceAsync((_controller?.SourcePosition ?? 0) + seconds);

    public Task SeekToAsync(double sourceSeconds) => SeekSourceAsync(sourceSeconds);

    public Task SeekToFractionAsync(double fraction) => SeekSourceAsync(Math.Clamp(fraction, 0, 1) * Duration);

    [RelayCommand]
    private async Task SelectAudioAsync(TrackOption? option)
    {
        if (_controller is not null && option?.Value is int ordinal)
        {
            await RunAsync(() => _controller.SelectAudioAsync(ordinal));
        }
    }

    [RelayCommand]
    private async Task SelectSubtitleAsync(TrackOption? option)
    {
        if (_controller is not null && option is not null)
        {
            await RunAsync(() => _controller.SelectSubtitleAsync(option.Value as SubtitleInventoryItemV3));
        }
    }

    [RelayCommand]
    private async Task SelectQualityAsync(TrackOption? option)
    {
        if (_controller is not null && option?.Value is string label)
        {
            await RunAsync(() => _controller.SelectQualityAsync(label));
        }
    }

    [RelayCommand]
    private void SelectSpeed(TrackOption? option)
    {
        if (option?.Value is double speed && _engine is not null && _party is null)
        {
            TryEngine(e => e.Player.SetProperty("speed", speed));
            foreach (TrackOption o in SpeedOptions)
            {
                o.IsSelected = o == option;
            }
        }
    }

    [RelayCommand]
    private async Task SkipSegmentAsync()
    {
        if (Skip is { } prompt && _controller is not null)
        {
            _markers?.Resolve(_controller.SourcePosition);
            Skip = null;
            if (_party is not null)
            {
                await _party.RequestSeekAsync(prompt.SkipTo, prompt.Kind == "recap" ? "skip_recap" : "skip_intro");
                return;
            }

            await _controller.SeekAsync(prompt.SkipTo);
        }
    }

    [RelayCommand]
    private void DismissSkip()
    {
        if (_controller is not null)
        {
            _markers?.Resolve(_controller.SourcePosition);
        }

        Skip = null;
    }

    [RelayCommand]
    private void ToggleInfo() => IsInfoVisible = !IsInfoVisible;

    /// <summary>The "Playback info" panel: server decision, live engine figures and the source file.</summary>
    public ObservableCollection<InfoSection> InfoSections { get; } = [];

    private long _lastInfoTick;

    partial void OnIsInfoVisibleChanged(bool value)
    {
        if (value)
        {
            RefreshInfo();
        }
    }

    private void RefreshInfo()
    {
        _lastInfoTick = Environment.TickCount64;
        IReadOnlyList<InfoSection> sections = PlaybackInfo.Build(_controller?.Plan, _controller?.Version, _engine?.ReadStats());

        // Update in place when the shape is unchanged, so the panel doesn't flicker every second.
        if (sections.Count == InfoSections.Count && sections.Select(x => x.Title).SequenceEqual(InfoSections.Select(x => x.Title)))
        {
            for (int i = 0; i < sections.Count; i++)
            {
                if (!sections[i].Rows.SequenceEqual(InfoSections[i].Rows))
                {
                    InfoSections[i] = sections[i];
                }
            }

            return;
        }

        InfoSections.Clear();
        foreach (InfoSection section in sections)
        {
            InfoSections.Add(section);
        }
    }

    [RelayCommand]
    private void ToggleMute() => IsMuted = !IsMuted;

    public void ChangeVolume(double delta) => Volume = Math.Clamp(Volume + delta, 0, 130);

    [RelayCommand]
    private void Screenshot() => TryEngine(e => e.Player.CommandAsync("screenshot", "video"));

    [RelayCommand]
    private async Task PlayNextAsync()
    {
        CancelCountdown();
        if (_nextEpisode is not { } next || _controller is null)
        {
            return;
        }

        await _controller.StopAsync();
        await PlayAsync(new PlayRequest(next.ContentId) { BandwidthCapKbps = _session.Preferences.MaxBitrateKbps });
    }

    [RelayCommand]
    private void CancelUpNext()
    {
        CancelCountdown();
        UpNext = null;
        _autoAdvances = 0;
    }

    [RelayCommand]
    private async Task CloseAsync()
    {
        CancelCountdown();
        if (_controller is not null)
        {
            await _controller.StopAsync();
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnEnded()
    {
        if (_party is not null)
        {
            return; // the room decides what happens at the end
        }

        if (_nextEpisode is not null && _session.Preferences.AutoPlayNext && _autoAdvances < 3)
        {
            if (UpNext is null)
            {
                ShowUpNext();
            }

            return;
        }

        _ = CloseAsync();
    }

    private void ShowUpNext()
    {
        if (_nextEpisode is not { } next)
        {
            return;
        }

        UpNext = new EpisodeRow(next, _session.Image(next.StillUrl), true);
        if (!_session.Preferences.AutoPlayNext || _autoAdvances >= 3)
        {
            // After three automatic episodes in a row, ask rather than continue ("still watching?").
            return;
        }

        CancelCountdown();
        var cts = new CancellationTokenSource();
        _countdown = cts;
        _ = RunCountdownAsync(cts.Token);
    }

    private async Task RunCountdownAsync(CancellationToken token)
    {
        IsUpNextCountingDown = true;
        try
        {
            for (UpNextCountdown = 10; UpNextCountdown > 0; UpNextCountdown--)
            {
                await Task.Delay(1000, token).ConfigureAwait(true);
            }

            _autoAdvances++;
            IsUpNextCountingDown = false;
            await PlayNextAsync();
        }
        catch (TaskCanceledException)
        {
            IsUpNextCountingDown = false;
        }
    }

    private void CancelCountdown()
    {
        _countdown?.Cancel();
        _countdown = null;
        IsUpNextCountingDown = false;
    }

    private async Task LoadNextEpisodeAsync(WatchDetail watch)
    {
        if (!watch.IsEpisode || watch.SeriesId is not { } seriesId || watch.SeasonNumber is not { } season || watch.EpisodeNumber is not { } episode)
        {
            return;
        }

        try
        {
            IReadOnlyList<Episode> thisSeason = await _session.Catalog.GetEpisodesAsync(seriesId, season);
            Episode? next = NextEpisodeResolver.Next(season, episode, null, thisSeason, null);
            if (next is null && season > 0)
            {
                IReadOnlyList<Season> seasons = await _session.Catalog.GetSeasonsAsync(seriesId);
                if (NextEpisodeResolver.NextSeason(season, seasons) is { } following)
                {
                    IReadOnlyList<Episode> nextSeason = await _session.Catalog.GetEpisodesAsync(seriesId, following.SeasonNumber);
                    next = NextEpisodeResolver.Next(season, episode, null, thisSeason, nextSeason);
                }
            }

            _nextEpisode = next;
        }
        catch (SiloApiException)
        {
            _nextEpisode = null;
        }
    }

    private async Task LoadTrickplayAsync(WatchDetail watch, WatchFileVersion version)
    {
        if (!version.TrickplayAvailable)
        {
            return;
        }

        try
        {
            _trickplay = await _session.Playback.GetTrickplayAsync(watch.ContentId, version.FileId);
            OnPropertyChanged(nameof(HasTrickplay));
        }
        catch (SiloApiException)
        {
            _trickplay = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        CancelCountdown();
        if (_party is not null)
        {
            await _party.DisposeAsync();
            _party = null;
        }

        if (_controller is not null)
        {
            await _controller.DisposeAsync();
            _controller = null;
        }

        if (_engine is not null)
        {
            _engine.PositionChanged -= OnEnginePosition;
            _engine.Dispose();
            _engine = null;
        }
    }
}
