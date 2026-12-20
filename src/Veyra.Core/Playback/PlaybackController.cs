using System.Net;
using Veyra.Core.Http;

namespace Veyra.Core.Playback;

/// <summary>What the viewer asked for when pressing Play.</summary>
public sealed record PlayRequest(string ContentId)
{
    /// <summary>A specific file (version); null picks the default.</summary>
    public string? FileId { get; init; }

    /// <summary>True resumes from the server's saved point; false starts from the beginning.</summary>
    public bool Resume { get; init; } = true;

    /// <summary>Start at this source position instead (e.g. after reconnecting).</summary>
    public double? StartPositionSeconds { get; init; }

    /// <summary>0-based audio stream chosen by the viewer; null lets the server choose.</summary>
    public int? AudioOrdinal { get; init; }

    public string QualityPreference { get; init; } = "auto";

    public int? BandwidthCapKbps { get; init; }

    /// <summary>Load and hold paused (Watch Party: nothing plays until the room says so).</summary>
    public bool StartPaused { get; init; }

    /// <summary>Never fall back to another version of the title (Watch Party pins the room's file).</summary>
    public bool PinFile { get; init; }
}

public enum PlaybackState
{
    Idle,
    Preparing,
    Playing,
    Paused,
    Buffering,
    Reconnecting,
    Ended,
    Failed,
}

/// <summary>
/// Drives one Silo playback session through protocol v3: start, adopt plan, 10-second progress
/// heartbeats, local or server seeks, track and quality replans, failure recovery and stop.
/// Engine events may arrive on any thread; this class raises its own events on that thread.
/// </summary>
public sealed class PlaybackController : IAsyncDisposable
{
    private const int MaxFailureRecoveries = 3;
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(10);

    private readonly PlaybackApi _api;
    private readonly IVideoEngine _engine;
    private readonly Func<DeviceEnvironment> _environment;
    private readonly string _subtitleCacheDir;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<string> _failedPlanKeys = [];

    private PlaybackCapabilities? _capabilities;
    private PlayRequest? _request;
    private string? _attemptId;
    private string? _planAttemptId;
    private int _attemptCount = 1;
    private long _sequence;
    private CancellationTokenSource? _heartbeat;
    private SelectedTracksV3? _tracks;
    private string _quality = "auto";
    private bool _stopped;

    public PlaybackController(PlaybackApi api, IVideoEngine engine, Func<DeviceEnvironment> environment, string subtitleCacheDir)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _subtitleCacheDir = subtitleCacheDir;
        _engine.Started += OnEngineStarted;
        _engine.EndOfMedia += OnEngineEnded;
        _engine.Failed += OnEngineFailed;
        _engine.PausedChanged += OnEnginePausedChanged;
    }

    public event EventHandler<PlaybackState>? StateChanged;

    /// <summary>Raised whenever a new plan is adopted (start, replan).</summary>
    public event EventHandler<PlaybackPlan>? PlanChanged;

    /// <summary>Raised when playback cannot continue, with a message fit for the viewer.</summary>
    public event EventHandler<string>? FatalError;

    public event EventHandler? Ended;

    /// <summary>
    /// Runs before the engine loads a new stream, with the plan it will play: the moment to set the display up
    /// (HDR, refresh rate) without disturbing playback. It must not throw; the engine waits for it.
    /// </summary>
    public Func<PlaybackPlan, CancellationToken, Task>? BeforeLoad { get; set; }

    public PlaybackState State { get; private set; } = PlaybackState.Idle;

    public WatchDetail? Watch { get; private set; }

    public WatchFileVersion? Version { get; private set; }

    public PlaybackPlan? Plan { get; private set; }

    public string? SessionId => Plan?.SessionId;

    /// <summary>Current position in source seconds (what the scrubber, markers and chapters use).</summary>
    public double SourcePosition => Plan is { } plan ? plan.Timeline.ToSource(_engine.Position) : 0;

    /// <summary>Length of the title: the plan's source duration, never the growing HLS duration.</summary>
    public double Duration => Plan?.Source?.DurationSeconds ?? Version?.DurationSeconds ?? 0;

    public int? SelectedAudioOrdinal => _tracks?.Audio?.Index;

    public int? SelectedSubtitleIndex => _tracks?.Subtitle?.Index;

    public string QualityPreference => _quality;

    /// <summary>Loads watch details, resolves the default subtitle, starts a session and begins playing.</summary>
    public async Task StartAsync(PlayRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _stopped = false;
            SetState(PlaybackState.Preparing);
            _request = request;
            _quality = request.QualityPreference;
            _capabilities = await _api.GetCapabilitiesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!_capabilities.SupportsV3 || string.IsNullOrEmpty(_capabilities.InstallationId))
            {
                Fail("This Silo server doesn't offer playback to this app.");
                return;
            }

            Watch = await _api.GetWatchAsync(request.ContentId, request.FileId, cancellationToken).ConfigureAwait(false);
            Version = Watch.PickVersion(request.FileId);
            if (Version is null)
            {
                Fail("This title has no playable file.");
                return;
            }

            int? subtitle = SubtitleResolver.Resolve(
                Watch.EffectiveSubtitleMode,
                Version.CombinedSubtitleCandidates(),
                Watch.EffectiveSubtitleLanguage,
                request.AudioOrdinal is { } a && a < Version.AudioTracks.Count ? Version.AudioTracks[a].Language : Version.EffectiveAudioLanguage,
                Watch.EffectiveShowForcedSubtitles ?? true,
                Watch.EffectiveSubtitleTrackSignature);

            _tracks = new SelectedTracksV3(
                request.AudioOrdinal is { } audio ? Track(Version.FileId, "audio", audio) : null,
                subtitle is { } s ? Track(Version.FileId, "subtitle", s) : null);

            await StartNewAttemptAsync(request.StartPositionSeconds ?? (request.Resume ? null : 0), cancellationToken).ConfigureAwait(false);
        }
        catch (SiloApiException ex)
        {
            Fail(ex.UserMessage);
        }
        catch (HttpRequestException)
        {
            Fail("Couldn't reach the server.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public void TogglePause() => _engine.SetPaused(!_engine.IsPaused);

    public void SetPaused(bool paused) => _engine.SetPaused(paused);

    /// <summary>Seeks to a source position: locally when the plan allows, else by asking the server to re-anchor.</summary>
    public async Task SeekAsync(double sourceSeconds, CancellationToken cancellationToken = default)
    {
        if (Plan is not { } plan)
        {
            return;
        }

        double target = Math.Clamp(sourceSeconds, 0, Duration > 0 ? Duration - 1 : double.MaxValue);
        if (plan.Timeline.CanSeekLocally(target))
        {
            _engine.Seek(plan.Timeline.ToPlayer(target));
            return;
        }

        await ReplanAsync("seek_reanchor", target, _tracks, failure: null, cancellationToken).ConfigureAwait(false);
    }

    public Task SeekRelativeAsync(double deltaSeconds, CancellationToken cancellationToken = default) =>
        SeekAsync(SourcePosition + deltaSeconds, cancellationToken);

    /// <summary>Switches audio to the N-th audio stream of the effective file.</summary>
    public async Task SelectAudioAsync(int ordinal, CancellationToken cancellationToken = default)
    {
        if (Plan is not { } plan)
        {
            return;
        }

        var tracks = new SelectedTracksV3(Track(plan.EffectiveMediaFileId, "audio", ordinal), _tracks?.Subtitle);
        await ReplanAsync("track_change", SourcePosition, tracks, failure: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Switches subtitles to an inventory row of the current plan, or off when null.</summary>
    public async Task SelectSubtitleAsync(SubtitleInventoryItemV3? item, CancellationToken cancellationToken = default)
    {
        if (Plan is not { } plan)
        {
            return;
        }

        if (item is { NativeSelectable: true, StreamIndex: { } streamIndex } && plan.IsDirect)
        {
            // Embedded track in the original file: switch now, then tell the server.
            _engine.SelectEmbeddedSubtitle(streamIndex);
        }

        var tracks = new SelectedTracksV3(_tracks?.Audio, item is null ? null : new TrackIdentityV3(item.TrackId, item.CombinedIndex));
        await ReplanAsync("track_change", SourcePosition, tracks, failure: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Changes quality to a rung label from <see cref="PlaybackPlan.AvailableQualities"/>, or "auto".</summary>
    public async Task SelectQualityAsync(string label, CancellationToken cancellationToken = default)
    {
        _quality = string.IsNullOrWhiteSpace(label) ? "auto" : label;
        await ReplanAsync("quality_change", SourcePosition, _tracks, failure: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stops the session with a final progress sample. Safe to call more than once.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        StopHeartbeat();
        PlaybackPlan? plan = Plan;
        double position = SourcePosition;
        bool paused = _engine.IsPaused;
        _engine.Unload();
        if (plan?.SessionId is { } sessionId && _capabilities?.InstallationId is { } installation)
        {
            Guid stopId = Guid.NewGuid();
            long sequence = Interlocked.Increment(ref _sequence);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    await _api.StopAsync(sessionId, installation, stopId, sequence, position, paused, cancellationToken).ConfigureAwait(false);
                    break;
                }
                catch (SiloApiException ex) when ((int)ex.Status is 0 or >= 500)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1 << attempt), cancellationToken).ConfigureAwait(false);
                }
                catch (SiloApiException)
                {
                    break;
                }
                catch (HttpRequestException)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1 << attempt), cancellationToken).ConfigureAwait(false);
                }
            }
        }

        SetState(PlaybackState.Idle);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        _engine.Started -= OnEngineStarted;
        _engine.EndOfMedia -= OnEngineEnded;
        _engine.Failed -= OnEngineFailed;
        _engine.PausedChanged -= OnEnginePausedChanged;
        _heartbeat?.Dispose();
        _gate.Dispose();
    }

    private async Task StartNewAttemptAsync(double? startPosition, CancellationToken cancellationToken)
    {
        if (_request is null || Version is null || _capabilities is null || _api.Client.Profile is not { } profile)
        {
            Fail("Choose a profile before playing.");
            return;
        }

        _attemptId = "va-" + Guid.NewGuid().ToString("N");
        _attemptCount = 1;
        _failedPlanKeys.Clear();
        _sequence = 0;
        DeviceEnvironment env = _environment();

        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["installation_id"] = _capabilities.InstallationId,
            ["protocol_version"] = 3,
            ["client_features"] = DeviceProfile.NegotiateFeatures(_capabilities),
            ["file_id"] = Version.FileId,
            ["profile_id"] = profile.ProfileId,
            ["playback_attempt_id"] = _attemptId,
            ["quality_preference"] = _quality,
            ["subtitle_fidelity_preference"] = "preserve",
            ["client_capabilities"] = DeviceProfile.ClientCapabilities(env),
            ["client_playback_context"] = DeviceProfile.PlaybackContext(env),
        };
        if (startPosition is { } start)
        {
            body["start_position"] = Math.Max(0, start);
        }

        if (_tracks?.Audio is { } audio)
        {
            body["audio_track_id"] = audio.Id;
            body["audio_track_index"] = audio.Index;
        }

        if (_tracks?.Subtitle is { } subtitle)
        {
            body["subtitle_track_id"] = subtitle.Id;
            body["subtitle_track_index"] = subtitle.Index;
        }

        if (_request.BandwidthCapKbps is { } cap)
        {
            body["bandwidth_cap_kbps"] = cap;
        }

        if (_request.PinFile && _capabilities.Has("fixed_media_file_v1"))
        {
            body["allow_alternate_versions"] = false;
        }

        if (_request.StartPaused)
        {
            _engine.SetPaused(true);
        }

        PlaybackDecision decision = await _api.StartAsync(body, cancellationToken).ConfigureAwait(false);
        await AdoptAsync(decision, forceReload: true, cancellationToken).ConfigureAwait(false);
        StartHeartbeat();
    }

    private async Task ReplanAsync(string operation, double sourcePosition, SelectedTracksV3? tracks, object? failure,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Plan is not { SessionId: { } sessionId } plan || _capabilities is null || _attemptId is null)
            {
                return;
            }

            DeviceEnvironment env = _environment();
            var body = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["installation_id"] = _capabilities.InstallationId,
                ["protocol_version"] = 3,
                ["operation"] = operation,
                ["playback_attempt_id"] = _attemptId,
                ["replan_request_id"] = "vr-" + Guid.NewGuid().ToString("N"),
                ["failed_plan_id"] = plan.PlanId,
                ["plan_attempt_id"] = _planAttemptId,
                ["plan_attempt_key"] = plan.PlanAttemptKey,
                ["attempted_plan_keys"] = _failedPlanKeys.ToArray(),
                ["attempt_count"] = Math.Clamp(_attemptCount, 1, 8),
                ["quality_preference"] = _quality,
                ["position_seconds"] = Math.Max(0, sourcePosition),
                ["selected_tracks"] = new
                {
                    audio = tracks?.Audio is { } a ? new { id = a.Id, index = a.Index } : null,
                    subtitle = tracks?.Subtitle is { } s ? new { id = s.Id, index = s.Index } : null,
                },
                ["client_features"] = DeviceProfile.NegotiateFeatures(_capabilities),
                ["client_capabilities"] = DeviceProfile.ClientCapabilities(env),
                ["client_playback_context"] = DeviceProfile.PlaybackContext(env),
            };
            if (failure is not null)
            {
                body["failure"] = failure;
            }

            if (_request?.BandwidthCapKbps is { } cap)
            {
                body["bandwidth_cap_kbps"] = cap;
            }

            try
            {
                PlaybackDecision decision = await _api.ReplanAsync(sessionId, body, cancellationToken).ConfigureAwait(false);
                _tracks = tracks;
                await AdoptAsync(decision, forceReload: operation is "seek_reanchor" or "failure_recovery" or "quality_change",
                    cancellationToken, sourcePosition).ConfigureAwait(false);
            }
            catch (SiloApiException ex) when (ex.Status == HttpStatusCode.Gone)
            {
                Fail("This playback session was ended by the server.");
            }
            catch (SiloApiException ex) when (ex.Status == HttpStatusCode.NotFound)
            {
                // Session expired server-side: start over at the same place.
                await StartNewAttemptAsync(sourcePosition, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (SiloApiException ex)
        {
            Fail(ex.UserMessage);
        }
        catch (HttpRequestException)
        {
            SetState(PlaybackState.Reconnecting);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AdoptAsync(PlaybackDecision decision, bool forceReload, CancellationToken cancellationToken, double? currentSource = null)
    {
        if (!decision.IsPlayable)
        {
            Fail(decision.Terminal?.Message ?? "The server couldn't prepare this title for playback.");
            return;
        }

        PlaybackPlan next = decision.PlaybackPlan! with { SessionId = decision.PlaybackPlan!.SessionId ?? decision.SessionId };
        PlaybackPlan? previous = Plan;
        Plan = next;
        _planAttemptId = "vp-" + Guid.NewGuid().ToString("N");
        _tracks = next.SelectedTracks ?? _tracks;

        Uri streamUrl = _api.Client.ResolveUrl(next.Stream.Url)
                        ?? throw new SiloApiException("invalid_response", "The server sent no stream address.");
        bool sameStream = previous is not null && previous.Delivery == next.Delivery &&
                          StripQuery(previous.Stream.Url) == StripQuery(next.Stream.Url);

        if (forceReload || !sameStream)
        {
            if (BeforeLoad is { } beforeLoad)
            {
                await beforeLoad(next, cancellationToken).ConfigureAwait(false);
            }

            double start = currentSource is { } source ? next.Timeline.ToPlayer(source) : next.Timeline.PlayerStartSeconds;
            _engine.Load(streamUrl, Math.Max(0, start));
        }

        if (next.IsDirect && next.SelectedTracks?.Audio?.Index is { } audioOrdinal)
        {
            _engine.SelectAudioOrdinal(audioOrdinal);
        }

        await ApplySubtitleAsync(next, cancellationToken).ConfigureAwait(false);
        PlanChanged?.Invoke(this, next);
    }

    private async Task ApplySubtitleAsync(PlaybackPlan plan, CancellationToken cancellationToken)
    {
        SubtitleDecisionV3 subtitle = plan.Subtitle;
        switch (subtitle.Mode)
        {
            case "render" or "convert" when subtitle.Embedded is { } embedded:
                _engine.SelectEmbeddedSubtitle(embedded.StreamIndex);
                break;
            case "render" or "convert" when subtitle.Artifact is { } artifact:
                string path = await CacheSubtitleAsync(artifact, cancellationToken).ConfigureAwait(false);
                SubtitleInventoryItemV3? row = subtitle.Inventory.FirstOrDefault(i => i.TrackId == subtitle.TrackId);
                _engine.AddSubtitleFile(path, row?.DisplayName, row?.Language, -plan.Timeline.TimelineOffsetSeconds);
                break;
            default:
                // off, or burn_in (drawn into the video by the server)
                _engine.SubtitlesOff();
                break;
        }
    }

    private async Task<string> CacheSubtitleAsync(SubtitleArtifactV3 artifact, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_subtitleCacheDir);
        string extension = artifact.Format switch
        {
            "webvtt" or "vtt" => ".vtt",
            "srt" or "subrip" => ".srt",
            "ass" or "ssa" => ".ass",
            "pgs" or "sup" => ".sup",
            _ => Path.GetExtension(StripQuery(artifact.Url)) is { Length: > 1 } e ? e : ".sub",
        };
        string name = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(StripQuery(artifact.Url))).AsSpan(0, 12)) + extension;
        string path = Path.Combine(_subtitleCacheDir, name);
        byte[] bytes = await _api.DownloadAuthorizedAsync(artifact.Url, cancellationToken).ConfigureAwait(false);
        await File.WriteAllBytesAsync(path, bytes, cancellationToken).ConfigureAwait(false);
        return path;
    }

    private void StartHeartbeat()
    {
        StopHeartbeat();
        var cts = new CancellationTokenSource();
        _heartbeat = cts;
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(ProgressInterval);
            try
            {
                while (await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false))
                {
                    await ReportProgressAsync(cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, CancellationToken.None);
    }

    private void StopHeartbeat()
    {
        _heartbeat?.Cancel();
        _heartbeat = null;
    }

    /// <summary>Sends one progress sample now (also called on pause, resume and seek).</summary>
    public async Task ReportProgressAsync(CancellationToken cancellationToken = default)
    {
        if (Plan?.SessionId is not { } sessionId || _capabilities?.InstallationId is not { } installation || _stopped)
        {
            return;
        }

        long sequence = Interlocked.Increment(ref _sequence);
        double position = SourcePosition;
        bool paused = _engine.IsPaused;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                await _api.ReportProgressAsync(sessionId, installation, sequence, position, paused, cancellationToken).ConfigureAwait(false);
                if (State == PlaybackState.Reconnecting)
                {
                    SetState(paused ? PlaybackState.Paused : PlaybackState.Playing);
                }

                return;
            }
            catch (SiloApiException ex) when (ex.Status == HttpStatusCode.Gone)
            {
                Fail("This playback session was ended by the server.");
                return;
            }
            catch (SiloApiException ex) when (ex.Status == HttpStatusCode.NotFound)
            {
                // The server lost the session (restart, idle expiry): begin a fresh attempt here.
                await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await StartNewAttemptAsync(position, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _gate.Release();
                }

                return;
            }
            catch (SiloApiException ex) when ((int)ex.Status is 0 or >= 500)
            {
                // Same sequence on retry: the server treats it as a replay.
            }
            catch (HttpRequestException)
            {
                SetState(PlaybackState.Reconnecting);
            }
        }
    }

    private void OnEngineStarted(object? sender, EventArgs e) =>
        SetState(_engine.IsPaused ? PlaybackState.Paused : PlaybackState.Playing);

    private void OnEnginePausedChanged(object? sender, bool paused)
    {
        if (State is PlaybackState.Playing or PlaybackState.Paused)
        {
            SetState(paused ? PlaybackState.Paused : PlaybackState.Playing);
            _ = ReportProgressAsync();
        }
    }

    private void OnEngineEnded(object? sender, EventArgs e)
    {
        SetState(PlaybackState.Ended);
        Ended?.Invoke(this, EventArgs.Empty);
    }

    private void OnEngineFailed(object? sender, string message)
    {
        if (_stopped || Plan is not { } plan)
        {
            return;
        }

        if (_attemptCount >= MaxFailureRecoveries)
        {
            Fail($"Playback failed: {message}");
            return;
        }

        _failedPlanKeys.Add(plan.PlanAttemptKey);
        _attemptCount++;
        _ = ReplanAsync("failure_recovery", SourcePosition, _tracks,
            new { classification = "player_failure", message = message.Length > 500 ? message[..500] : message, decoder_name = "mpv" },
            CancellationToken.None);
    }

    private void Fail(string message)
    {
        StopHeartbeat();
        SetState(PlaybackState.Failed);
        FatalError?.Invoke(this, message);
    }

    private void SetState(PlaybackState state)
    {
        if (State == state)
        {
            return;
        }

        State = state;
        StateChanged?.Invoke(this, state);
    }

    private static TrackIdentityV3 Track(string fileId, string kind, int ordinal) => new($"file:{fileId}:{kind}:{ordinal}", ordinal);

    private static string StripQuery(string url)
    {
        int q = url.IndexOf('?', StringComparison.Ordinal);
        return q < 0 ? url : url[..q];
    }
}
