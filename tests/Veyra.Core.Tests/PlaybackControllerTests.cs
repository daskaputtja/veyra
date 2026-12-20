using System.Net;
using System.Text;
using System.Text.Json;
using Veyra.Core.Http;
using Veyra.Core.Models;
using Veyra.Core.Playback;
using Xunit;

namespace Veyra.Core.Tests;

public sealed class PlaybackControllerTests : IDisposable
{
    private static readonly ClientIdentity Identity = new("veyra-test-device", "Test PC", "0.1.0", "10.0.26100");
    private readonly string _cache = Path.Combine(Path.GetTempPath(), "veyra-subs-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_cache))
        {
            Directory.Delete(_cache, true);
        }
    }

    private const string Capabilities = """
        {"installation_id":"inst-1","revision":"r1","state":"available","allowed":true,"protocol_versions":[3],
         "features":["playback_plan_v3","seek_reanchor_v1","subrip_sidecar_v1","embedded_subtitles_v1","trickplay_v1"],
         "deliveries":["original_http","hls"]}
        """;

    private const string Watch = """
        {"content_id":"ep-1","type":"episode","title":"Pilot","series_id":"s-1","series_title":"Test Show","season_number":1,"episode_number":1,
         "subtitles":[],"effective_subtitle_mode":"always","effective_subtitle_language":"en","effective_show_forced_subtitles":true,
         "versions":[{"file_id":"f-9","resolution":"1080p","codec_video":"hevc","codec_audio":"ac3","hdr":false,"container":"mkv",
           "duration_seconds":2700,"bitrate":8000,"file_size":1,"added_at":"2026-01-01T00:00:00Z","trickplay_available":true,
           "audio_tracks":[{"codec":"ac3","channels":6,"language":"en","default":true},{"codec":"aac","channels":2,"language":"fr","default":false}],
           "subtitle_tracks":[{"index":0,"codec":"subrip","language":"en","forced":false,"default":false,"external":false,"hearing_impaired":false}],
           "marker_segments":[{"kind":"intro","start_seconds":60,"end_seconds":120}]}]}
        """;

    private static string Decision(string delivery, string url, double offset = 0, bool canSeek = true, string subtitleBlock = """{"mode":"off","inventory":[]}""") => $$$"""
        {"protocol_version":3,"outcome":"playable","session_id":"sess-1","server_features":[],
         "playback_plan":{"plan_id":"plan:{{{Guid.NewGuid():N}}}","plan_attempt_key":"v3:k","session_id":"sess-1","delivery":"{{{delivery}}}",
           "stream":{"url":"{{{url}}}","protocol":"http_progressive","headers":{},"header_refresh":"none"},
           "timeline":{"source_start_seconds":0,"stream_origin_seconds":{{{offset}}},"player_start_seconds":12.5,"timeline_offset_seconds":{{{offset}}},
                       "can_seek_anywhere":{{{(canSeek ? "true" : "false")}}},"seek_restoration":"player_position"},
           "selected_tracks":{},"subtitle":{{{subtitleBlock}}},
           "available_qualities":[{"label":"1080p-high","preserves_source":false}],"degradation_warnings":[],"decision_reason":"validated_original_playback",
           "requested_media_file_id":"f-9","effective_media_file_id":"f-9","source":{"media_file_id":"f-9","duration_seconds":2700} } }
        """;

    [Fact]
    public async Task StartsSessionWithResolvedSubtitleAndLoadsStream()
    {
        var server = NewServer(Decision("original_http", "/api/v2/stream/sess-1?st=tok", subtitleBlock: """
            {"mode":"render","track_id":"file:f-9:subtitle:0","embedded":{"stream_index":3},"inventory":[
              {"track_id":"file:f-9:subtitle:0","combined_index":0,"source":"embedded","codec":"subrip","language":"en","forced":false,"default":false,
               "hearing_impaired":false,"delivery":"sidecar","stream_index":3,"native_selectable":true}]}
            """));
        var engine = new FakeEngine();
        await using var controller = NewController(server, engine);

        await controller.StartAsync(new PlayRequest("ep-1"));

        Assert.Equal(PlaybackState.Preparing, controller.State);
        Assert.Equal("https://silo.test/api/v2/stream/sess-1?st=tok", engine.Loaded!.AbsoluteUri);
        Assert.Equal(12.5, engine.LoadedAt);
        Assert.Equal(3, engine.EmbeddedSubtitle);
        Assert.Equal("Direct play", controller.Plan!.DeliveryLabel);

        using JsonDocument start = JsonDocument.Parse(server.Bodies.Single(b => b.Contains("playback_attempt_id", StringComparison.Ordinal)));
        JsonElement root = start.RootElement;
        Assert.Equal("f-9", root.GetProperty("file_id").GetString());
        Assert.Equal("p-1", root.GetProperty("profile_id").GetString());
        Assert.Equal("inst-1", root.GetProperty("installation_id").GetString());
        Assert.Equal(0, root.GetProperty("subtitle_track_index").GetInt32());
        Assert.Equal("file:f-9:subtitle:0", root.GetProperty("subtitle_track_id").GetString());
        Assert.False(root.TryGetProperty("start_position", out _));
        Assert.False(root.TryGetProperty("audio_track_index", out _));
        string[] features = root.GetProperty("client_features").EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Equal(new[] { "playback_plan_v3", "seek_reanchor_v1", "embedded_subtitles_v1", "subrip_sidecar_v1" }, features);
        JsonElement original = root.GetProperty("client_playback_context").GetProperty("deliveries").GetProperty("original_http");
        Assert.Contains("client_managed_dynamic_range_v1", original.GetProperty("validated_claims").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("declared", root.GetProperty("client_capabilities").GetProperty("video_evidence").GetString());

        engine.RaiseStarted();
        Assert.Equal(PlaybackState.Playing, controller.State);
    }

    [Fact]
    public async Task BeforeLoadRunsWithThePlanBeforeTheEngineLoads()
    {
        var server = NewServer(Decision("original_http", "/api/v2/stream/s?st=t"));
        var engine = new FakeEngine();
        await using var controller = NewController(server, engine);
        Uri? loadedWhenPrepared = new("https://not.yet/");
        PlaybackPlan? prepared = null;
        controller.BeforeLoad = (plan, _) =>
        {
            prepared = plan;
            loadedWhenPrepared = engine.Loaded;
            return Task.CompletedTask;
        };

        await controller.StartAsync(new PlayRequest("ep-1"));

        Assert.NotNull(prepared);
        Assert.Equal("f-9", prepared!.EffectiveMediaFileId);
        Assert.Null(loadedWhenPrepared);
        Assert.NotNull(engine.Loaded);
    }

    [Fact]
    public async Task StartOverSendsZeroStartPosition()
    {
        var server = NewServer(Decision("original_http", "/api/v2/stream/s?st=t"));
        await using var controller = NewController(server, new FakeEngine());

        await controller.StartAsync(new PlayRequest("ep-1") { Resume = false });

        using JsonDocument start = JsonDocument.Parse(server.Bodies.Single(b => b.Contains("playback_attempt_id", StringComparison.Ordinal)));
        Assert.Equal(0, start.RootElement.GetProperty("start_position").GetDouble());
    }

    [Fact]
    public async Task ReportsSourcePositionsAndStopsWithFinalSample()
    {
        var server = NewServer(Decision("server_remux_hls", "/api/v2/playback/transcode/sess-1/st/t/master.m3u8", offset: 300));
        var engine = new FakeEngine { Position = 20 };
        await using var controller = NewController(server, engine);
        await controller.StartAsync(new PlayRequest("ep-1"));

        await controller.ReportProgressAsync();
        await controller.StopAsync();

        using JsonDocument progress = JsonDocument.Parse(server.BodyFor("POST /api/v2/playback/sess-1/progress"));
        Assert.Equal(320, progress.RootElement.GetProperty("position").GetDouble());
        Assert.Equal(1, progress.RootElement.GetProperty("sequence").GetInt64());
        using JsonDocument stop = JsonDocument.Parse(server.BodyFor("DELETE /api/v2/playback/sess-1"));
        Assert.Equal(2, stop.RootElement.GetProperty("sequence").GetInt64());
        Assert.Equal(320, stop.RootElement.GetProperty("position").GetDouble());
        Assert.True(Guid.TryParse(stop.RootElement.GetProperty("stop_id").GetString(), out _));
        Assert.True(engine.Unloaded);
    }

    [Fact]
    public async Task SeeksLocallyWhenPlanAllows()
    {
        var server = NewServer(Decision("original_http", "/api/v2/stream/s?st=t"));
        var engine = new FakeEngine();
        await using var controller = NewController(server, engine);
        await controller.StartAsync(new PlayRequest("ep-1"));

        await controller.SeekAsync(600);

        Assert.Equal(600, engine.SeekedTo);
        Assert.DoesNotContain(server.Routes, r => r.EndsWith("/replan", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReanchorsThroughServerWhenWindowIsOpenEnded()
    {
        var server = NewServer(Decision("server_remux_hls", "/api/v2/playback/transcode/sess-1/st/a/master.m3u8", offset: 100, canSeek: false));
        server.On("POST /api/v2/playback/sess-1/replan", _ => Json(Decision("server_remux_hls", "/api/v2/playback/transcode/sess-1/st/b/master.m3u8", offset: 900, canSeek: false)));
        var engine = new FakeEngine();
        await using var controller = NewController(server, engine);
        await controller.StartAsync(new PlayRequest("ep-1"));

        await controller.SeekAsync(950);

        using JsonDocument replan = JsonDocument.Parse(server.BodyFor("POST /api/v2/playback/sess-1/replan"));
        Assert.Equal("seek_reanchor", replan.RootElement.GetProperty("operation").GetString());
        Assert.Equal(950, replan.RootElement.GetProperty("position_seconds").GetDouble());
        Assert.False(replan.RootElement.TryGetProperty("failure", out _));
        Assert.EndsWith("/st/b/master.m3u8", engine.Loaded!.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal(50, engine.LoadedAt);
    }

    [Fact]
    public async Task LoadsSidecarSubtitleWithAccountCredentials()
    {
        var server = NewServer(Decision("original_http", "/api/v2/stream/s?st=t", subtitleBlock: """
            {"mode":"convert","track_id":"file:f-9:subtitle:0","artifact":{"url":"/api/v2/stream/sess-1/subtitles/0.vtt?file_id=f-9","mime_type":"text/vtt","format":"webvtt","timing_origin_seconds":0},
             "inventory":[{"track_id":"file:f-9:subtitle:0","combined_index":0,"source":"external","language":"en","forced":false,"default":false,"hearing_impaired":false,"delivery":"sidecar"}]}
            """));
        server.On("GET /api/v2/stream/sess-1/subtitles/0.vtt", _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("WEBVTT\n") });
        var engine = new FakeEngine();
        await using var controller = NewController(server, engine);

        await controller.StartAsync(new PlayRequest("ep-1"));

        Assert.NotNull(engine.SubtitleFile);
        Assert.Equal("WEBVTT\n", File.ReadAllText(engine.SubtitleFile!));
        HttpRequestMessage sidecar = server.Requests.Single(r => r.RequestUri!.AbsolutePath.EndsWith(".vtt", StringComparison.Ordinal));
        Assert.Equal("Bearer access", sidecar.Headers.Authorization!.ToString());
        Assert.Equal("?file_id=f-9", sidecar.RequestUri!.Query);
    }

    [Fact]
    public async Task TerminalDecisionReportsMessage()
    {
        var server = NewServer("""{"protocol_version":3,"outcome":"adaptation_unavailable","server_features":[],"terminal":{"reason":"transcode_limit_reached","message":"The server is busy.","retryable":true}}""");
        await using var controller = NewController(server, new FakeEngine());
        string? error = null;
        controller.FatalError += (_, m) => error = m;

        await controller.StartAsync(new PlayRequest("ep-1"));

        Assert.Equal(PlaybackState.Failed, controller.State);
        Assert.Equal("The server is busy.", error);
    }

    [Fact]
    public async Task EngineFailureTriggersFailureRecoveryReplan()
    {
        var server = NewServer(Decision("original_http", "/api/v2/stream/s?st=t"));
        server.On("POST /api/v2/playback/sess-1/replan", _ => Json(Decision("server_transcode_hls", "/api/v2/playback/transcode/sess-1/st/x/master.m3u8")));
        var engine = new FakeEngine();
        await using var controller = NewController(server, engine);
        await controller.StartAsync(new PlayRequest("ep-1"));
        var replanned = new TaskCompletionSource();
        controller.PlanChanged += (_, p) => { if (p.Delivery == "server_transcode_hls") replanned.TrySetResult(); };

        engine.RaiseFailed("decoder init failed");
        await replanned.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using JsonDocument replan = JsonDocument.Parse(server.BodyFor("POST /api/v2/playback/sess-1/replan"));
        Assert.Equal("failure_recovery", replan.RootElement.GetProperty("operation").GetString());
        Assert.Equal("player_failure", replan.RootElement.GetProperty("failure").GetProperty("classification").GetString());
        Assert.Equal("v3:k", replan.RootElement.GetProperty("attempted_plan_keys")[0].GetString());
        Assert.Equal(2, replan.RootElement.GetProperty("attempt_count").GetInt32());
        Assert.Equal("Transcoding", controller.Plan!.DeliveryLabel);
    }

    [Fact]
    public void MarkerTrackerOffersAndAutoSkips()
    {
        var markers = new[] { new MarkerOccurrence("intro", 60, 120, null), new MarkerOccurrence("credits", 2500, 2700, null) };
        var ask = new MarkerTracker(markers, IntroSkipMode.Ask);
        Assert.Null(ask.Evaluate(30));
        Assert.Equal(new SkipPrompt("intro", 120, false), ask.Evaluate(61));
        ask.Resolve(61);
        Assert.Null(ask.Evaluate(90));
        Assert.Equal("Skip credits", ask.Evaluate(2600)!.Label);

        var always = new MarkerTracker(markers, IntroSkipMode.Always);
        Assert.True(always.Evaluate(60)!.Automatic);
        Assert.Null(always.Evaluate(61));
        Assert.Null(new MarkerTracker(markers, IntroSkipMode.Never).Evaluate(70));
        Assert.Equal(2500, ask.FinalCreditsStart());
    }

    [Fact]
    public void Credits_and_recap_follow_their_own_settings()
    {
        MarkerOccurrence[] markers =
        [
            new("recap", 0, 40, null),
            new("intro", 40, 90, null),
            new("credits", 2500, 2600, null),
        ];
        var tracker = new MarkerTracker(markers, IntroSkipMode.Ask, creditsMode: IntroSkipMode.Always, recapMode: IntroSkipMode.Never);

        Assert.Null(tracker.Evaluate(10));
        Assert.Equal(new SkipPrompt("intro", 90, false), tracker.Evaluate(50));
        SkipPrompt? credits = tracker.Evaluate(2510);
        Assert.Equal(new SkipPrompt("credits", 2600, true), credits);
        Assert.Equal("Credits skipped", credits!.Label);
        Assert.Null(tracker.Evaluate(2520)); // automatic skips happen once
        Assert.Equal(["recap", "intro", "credits"], tracker.Kinds);
        Assert.Equal(IntroSkipMode.Ask, MarkerTracker.ParseMode("something else"));
    }

    [Fact]
    public void NextEpisodeNeverRollsIntoSpecials()
    {
        Episode E(int s, int e) => new($"s{s}e{e}", s, e, null, $"E{e}", null, null, 45, null, null, null, null, null);
        var season1 = new[] { E(1, 1), E(1, 2), E(1, 3) };
        var season2 = new[] { E(2, 1), E(2, 2) };
        Assert.Equal("s1e2", NextEpisodeResolver.Next(1, 1, null, season1, season2)!.ContentId);
        Assert.Equal("s1e3", NextEpisodeResolver.Next(1, 1, 2, season1, season2)!.ContentId);
        Assert.Equal("s2e1", NextEpisodeResolver.Next(1, 3, null, season1, season2)!.ContentId);
        Assert.Null(NextEpisodeResolver.Next(0, 5, null, [E(0, 5)], season2));
        var seasons = new[]
        {
            new Season("sp", 0, true, "Specials", null, null, 2, null, null, null),
            new Season("x1", 1, false, "Season 1", null, null, 3, null, null, null),
            new Season("x2", 2, false, "Season 2", null, null, 2, null, null, null),
        };
        Assert.Equal(2, NextEpisodeResolver.NextSeason(1, seasons)!.SeasonNumber);
        Assert.Equal(1, NextEpisodeResolver.NextSeason(0, seasons)!.SeasonNumber);
    }

    [Fact]
    public void TrickplayTileMath()
    {
        var manifest = new WatchTrickplay("f", 10_000, 320, 180, 10, 10, 250,
            [new WatchTrickplaySheet(0, "/a/0.jpg"), new WatchTrickplaySheet(1, "/a/1.jpg"), new WatchTrickplaySheet(2, "/a/2.jpg")],
            DateTimeOffset.UtcNow.AddDays(1));
        Assert.Equal(new TrickplayTile("/a/0.jpg", 0, 0, 320, 180), manifest.TileAt(0));
        Assert.Equal(new TrickplayTile("/a/1.jpg", 320 * 3, 180 * 2, 320, 180), manifest.TileAt(1230));
        Assert.Equal("/a/2.jpg", manifest.TileAt(1e9)!.SheetUrl);
    }

    [Fact]
    public void InitialSeasonPrefersPlayTargetThenProgress()
    {
        Season S(int n, int watched, int count, int inProgress = 0) =>
            new($"s{n}", n, n == 0, $"S{n}", null, null, count, null, null,
                new WatchRollup(watched == count, watched, count - watched, inProgress, inProgress > 0, null, null));
        var seasons = new[] { S(0, 0, 2), S(1, 10, 10), S(2, 3, 8), S(3, 0, 8) };
        Assert.Equal(3, Catalog.CatalogService.InitialSeason(seasons, 3)!.SeasonNumber);
        Assert.Equal(2, Catalog.CatalogService.InitialSeason(seasons, null)!.SeasonNumber);
    }

    private PlaybackController NewController(FakeServer server, FakeEngine engine)
    {
        var client = new SiloClient(new Uri("https://silo.test/"), Identity, server);
        client.SetTokens(client.CreateTokens("access", "refresh", 28800));
        client.Profile = new ProfileProof("p-1", null);
        var env = new DeviceEnvironment("0.1.0", null, "dev", "10.0.26100", "Contoso", "Desk", "GPU", "mpv 0.40", ["h264", "hevc"], false, "mon-1", "speaker", "ep-1");
        return new PlaybackController(new PlaybackApi(client), engine, () => env, _cache);
    }

    private static FakeServer NewServer(string decision)
    {
        var server = new FakeServer();
        server.On("GET /api/v2/playback/capabilities", _ => Json(Capabilities));
        server.On("GET /api/v2/watch/ep-1", _ => Json(Watch));
        server.On("POST /api/v2/playback/start", _ => Json(decision, HttpStatusCode.Created));
        server.On("POST /api/v2/playback/sess-1/progress", _ => Json("""{"outcome":"applied","accepted":{"sequence":1,"position":1,"is_paused":false}}"""));
        server.On("DELETE /api/v2/playback/sess-1", _ => Json("""{"outcome":"stopped","stop_id":"x"}"""));
        return server;
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

internal sealed class FakeEngine : IVideoEngine
{
    public double Position { get; set; }

    public bool IsPaused { get; private set; }

    public Uri? Loaded { get; private set; }

    public double LoadedAt { get; private set; }

    public double? SeekedTo { get; private set; }

    public int? EmbeddedSubtitle { get; private set; }

    public string? SubtitleFile { get; private set; }

    public bool Unloaded { get; private set; }

    public event EventHandler? Started;

    public event EventHandler? EndOfMedia;

    public event EventHandler<string>? Failed;

    public event EventHandler<bool>? PausedChanged;

    public void Load(Uri url, double playerStartSeconds)
    {
        Loaded = url;
        LoadedAt = playerStartSeconds;
    }

    public void SetPaused(bool paused)
    {
        IsPaused = paused;
        PausedChanged?.Invoke(this, paused);
    }

    public void Seek(double playerSeconds) => SeekedTo = playerSeconds;

    public void SelectAudioOrdinal(int ordinal)
    {
    }

    public void SelectEmbeddedSubtitle(int ffmpegStreamIndex) => EmbeddedSubtitle = ffmpegStreamIndex;

    public void AddSubtitleFile(string path, string? title, string? language, double delaySeconds) => SubtitleFile = path;

    public void SubtitlesOff() => EmbeddedSubtitle = null;

    public void Unload() => Unloaded = true;

    public bool IsStalled { get; set; }

    public double Rate { get; private set; } = 1;

    public void SetRate(double rate) => Rate = rate;

    public bool IsBuffered(double playerSeconds) => false;

    public void RaiseStarted() => Started?.Invoke(this, EventArgs.Empty);

    public void RaiseFailed(string message) => Failed?.Invoke(this, message);

    public void RaiseEnded() => EndOfMedia?.Invoke(this, EventArgs.Empty);
}
