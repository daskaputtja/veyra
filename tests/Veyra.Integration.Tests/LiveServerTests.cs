using Veyra.Core.Auth;
using Veyra.Core.Catalog;
using Veyra.Core.Http;
using Veyra.Core.Models;
using Veyra.Core.Playback;
using Veyra.Core.Servers;
using Veyra.Mpv;
using Veyra.Presentation.Playback;
using Xunit;
using Xunit.Abstractions;

namespace Veyra.Integration.Tests;

/// <summary>
/// End-to-end against a real Silo server (and real libmpv for playback). Runs only when
/// VEYRA_LIVE_SERVER is set, e.g. "127.0.0.1:8090", with VEYRA_LIVE_USER / VEYRA_LIVE_PASSWORD.
/// The server needs a Movies library containing "Second Feature" (HEVC, 2 audio tracks, embedded SRT)
/// and a TV library with "Test Show" season 1.
/// </summary>
public sealed class LiveServerTests(ITestOutputHelper output)
{
    private static readonly string? Address = Environment.GetEnvironmentVariable("VEYRA_LIVE_SERVER");
    private static readonly ClientIdentity Identity = new("veyra-live-test", "Integration PC", "0.1.0", "10.0.26100");

    [Fact]
    public async Task ConnectsSignsInAndBrowsesEverySurface()
    {
        if (Address is null) return;
        using var connector = new ServerConnector(Identity);
        ServerConnection connection = await connector.ConnectAsync(Address);
        output.WriteLine($"Connected: {connection.Name} {connection.BaseUri} id={connection.ServerId} v{connection.ServerVersion}");
        Assert.False(connection.NeedsSetup);

        using var client = new SiloClient(connection.BaseUri, Identity);
        var auth = new AuthService(client);
        Account account = await auth.LoginAsync(User, Password);
        Assert.Equal(User, account.Username);

        ProfileCollection profiles = await auth.ListProfilesAsync();
        Profile profile = profiles.Items.First(p => !p.HasPin);
        auth.SelectProfile(profile);

        var catalog = new CatalogService(client) { Widths = ArtworkWidths.ForScale(1.5) };
        IReadOnlyList<UserLibrary> libraries = await catalog.GetLibrariesAsync();
        Assert.Contains(libraries, l => l.Kind == LibraryKind.Video);

        HomeScreen home = await catalog.GetHomeAsync();
        output.WriteLine($"Home: hero={home.Hero?.Title} rows={string.Join(", ", home.Rows.Select(r => $"{r.Title}({r.Items.Count})"))}");

        UserLibrary movies = libraries.First(l => l.Type == "movies");
        CatalogBrowsePage page = await catalog.BrowseAsync(new CatalogQuery { LibraryId = movies.Id, SortField = "title" });
        Assert.Contains(page.Items, i => i.Title == "Second Feature");
        Assert.Equal(page.Items.OrderBy(i => i.Title, StringComparer.OrdinalIgnoreCase).Select(i => i.Title), page.Items.Select(i => i.Title));

        CatalogItem second = page.Items.First(i => i.Title == "Second Feature");
        CatalogItemDetail detail = await catalog.GetItemAsync(second.ContentId, movies.Id);
        FileVersion version = Assert.Single(detail.Versions);
        Assert.Equal("hevc", version.CodecVideo);
        Assert.Equal(2, version.AudioTracks!.Count);
        output.WriteLine($"Detail: {detail.Title} ({detail.Year}) {version.Summary}");

        await catalog.SetFavoriteAsync(detail.ContentId, true);
        Assert.True((await catalog.GetItemAsync(detail.ContentId)).UserState!.IsFavorite);
        await catalog.SetFavoriteAsync(detail.ContentId, false);
        Assert.False((await catalog.GetItemAsync(detail.ContentId)).UserState!.IsFavorite);

        UserLibrary tv = libraries.First(l => l.Type == "series");
        CatalogBrowsePage shows = await catalog.BrowseAsync(new CatalogQuery { LibraryId = tv.Id });
        CatalogItem show = shows.Items.First(i => i.IsSeries);
        IReadOnlyList<Season> seasons = await catalog.GetSeasonsAsync(show.ContentId, tv.Id);
        Season season = CatalogService.InitialSeason(seasons, null)!;
        IReadOnlyList<Episode> episodes = await catalog.GetEpisodesAsync(show.ContentId, season.SeasonNumber, tv.Id);
        Assert.Equal(3, episodes.Count);
        Assert.Equal("s1e2".Length, $"s{episodes[1].SeasonNumber}e{episodes[1].EpisodeNumber}".Length);
        Assert.Equal(episodes[1].ContentId, NextEpisodeResolver.Next(1, 1, null, episodes, null)!.ContentId);

        CatalogBrowsePage search = await catalog.SearchAsync("Second Feature"); // The Postgres provider here matches whole titles, not single words.
        Assert.Contains(search.Items, i => i.ContentId == second.ContentId);

        IReadOnlyList<RecommendationRow> forYou = await catalog.GetForYouAsync();
        output.WriteLine($"For You: {string.Join(", ", forYou.Select(r => $"{r.Title}({r.Items.Count})"))}");
        LibraryCollectionTab collections = await catalog.GetLibraryCollectionsAsync(movies.Id);
        output.WriteLine($"Collections groups: {collections.Ordered().Count}");
        HomeScreen libraryHome = await catalog.GetLibraryHomeAsync(movies.Id);
        output.WriteLine($"Library rows: {string.Join(", ", libraryHome.Rows.Select(r => r.Title))}");

        var personal = new PersonalService(client, () => catalog.Widths);
        await catalog.SetFavoriteAsync(second.ContentId, true);
        await catalog.SetWatchlistAsync(second.ContentId, true);
        Assert.Contains((await personal.GetFavoritesAsync()).Items, i => i.ContentId == second.ContentId);
        Assert.Contains((await personal.GetWatchlistAsync()).Items, i => i.ContentId == second.ContentId);
        await catalog.SetFavoriteAsync(second.ContentId, false);
        await catalog.SetWatchlistAsync(second.ContentId, false);
        output.WriteLine($"Personal collections: {(await personal.GetCollectionsAsync()).Count}");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Calendar calendar = await personal.GetCalendarAsync(today.AddDays(-14), today.AddDays(14), "all", "Europe/London");
        output.WriteLine($"Calendar days: {calendar.Events.Count}");
        NotificationListOutputBody inbox = await personal.GetNotificationsAsync();
        output.WriteLine($"Notifications: {inbox.Items.Count}, unread {await personal.GetUnreadNotificationCountAsync()}, cutoff {inbox.ReadCutoff}");
        if (inbox.ReadCutoff is { } cutoff)
        {
            await personal.MarkAllNotificationsReadAsync(cutoff);
        }

        FeatureStatus requests = await personal.GetRequestStatusAsync();
        output.WriteLine($"Requests: enabled={requests.RequestsEnabled} state={requests.State}");
        if (requests.IsAvailable)
        {
            output.WriteLine($"My requests: {(await personal.GetMyRequestsAsync()).Items.Count}");
        }

        await auth.LogoutAsync();
        Assert.False(client.IsSignedIn);
    }

    [Fact]
    public async Task PlaysHevcFileThroughMpvAndSwitchesTracks()
    {
        if (Address is null) return;
        using var connector = new ServerConnector(Identity);
        ServerConnection connection = await connector.ConnectAsync(Address);
        using var client = new SiloClient(connection.BaseUri, Identity);
        var auth = new AuthService(client);
        await auth.LoginAsync(User, Password);
        auth.SelectProfile((await auth.ListProfilesAsync()).Items.First(p => !p.HasPin));
        var catalog = new CatalogService(client);
        CatalogItem movie = (await catalog.SearchAsync("Second Feature")).Items.First(i => i.Title == "Second Feature");

        using MpvPlayer mpv = MpvPlayer.Create(new MpvPlayerOptions { VideoOutput = "null", AudioOutput = "null", HardwareDecoding = "no", LogLevel = "warn" });
        mpv.Log += (_, e) => output.WriteLine($"mpv[{e.Level}] {e.Prefix}: {e.Text}");
        using var engine = new MpvVideoEngine(mpv);
        var env = new DeviceEnvironment("0.1.0", null, "dev", "10.0.26100", "Test", "PC", null, "libmpv", [], false, "mon", "speaker", "ep");
        string cache = Path.Combine(Path.GetTempPath(), "veyra-live-subs");
        await using var controller = new PlaybackController(new PlaybackApi(client), engine, () => env, cache);
        string? fatal = null;
        controller.FatalError += (_, m) => fatal = m;
        var playing = new TaskCompletionSource();
        controller.StateChanged += (_, s) => { if (s == PlaybackState.Playing) playing.TrySetResult(); };

        await controller.StartAsync(new PlayRequest(movie.ContentId) { Resume = false });
        Assert.Null(fatal);
        PlaybackPlan plan = controller.Plan!;
        output.WriteLine($"Plan: {plan.Delivery} ({plan.DecisionReason}) url={plan.Stream.Url[..Math.Min(60, plan.Stream.Url.Length)]}… subtitle={plan.Subtitle.Mode} inventory={plan.Subtitle.Inventory.Count}");
        Assert.Equal("original_http", plan.Delivery);
        await playing.Task.WaitAsync(TimeSpan.FromSeconds(20));

        await WaitUntil(() => controller.SourcePosition > 1.5, "playback to advance");
        await controller.ReportProgressAsync();

        // The playback info panel, built from the real plan and real mpv figures.
        IReadOnlyList<InfoSection> info = PlaybackInfo.Build(controller.Plan, controller.Version, engine.ReadStats());
        foreach (InfoSection section in info)
        {
            output.WriteLine(section.Title.ToUpperInvariant());
            foreach (InfoRow row in section.Rows)
            {
                output.WriteLine($"  {row.Label,-20} {row.Value}");
            }
        }

        string Row(string sectionTitle, string label) =>
            info.Single(x => x.Title == sectionTitle).Rows.Single(r => r.Label == label).Value;
        Assert.Equal("Direct play", Row("Player", "Play method"));
        Assert.Equal("The original file plays as is", Row("Player", "Why"));
        Assert.StartsWith("HEVC", Row("Source file", "Video codec"), StringComparison.Ordinal);
        Assert.Equal("HEVC", Row("Playback stream", "Video codec"));
        Assert.Equal(Row("Source file", "Resolution"), Row("Video", "Video resolution"));
        Assert.Equal("Software", Row("Video", "Decoder"));
        Assert.StartsWith("mpv", Row("Player", "Player"), StringComparison.Ordinal);

        // Audio: switch to the French track (ordinal 1) and check mpv follows.
        await controller.SelectAudioAsync(1);
        await WaitUntil(() => mpv.GetTracks().Any(t => t.Type == "audio" && t.IsSelected && t.Language == "fre"), "French audio selected");
        Assert.Null(fatal);

        // Subtitles: pick the embedded English track from the plan's inventory.
        SubtitleInventoryItemV3 english = controller.Plan!.Subtitle.Inventory.First(i => i.Language is "en" or "eng");
        output.WriteLine($"Subtitle row: {english.DisplayName} delivery={english.Delivery} native={english.NativeSelectable} stream={english.StreamIndex}");
        await controller.SelectSubtitleAsync(english);
        await WaitUntil(() => mpv.GetTracks().Any(t => t.Type == "sub" && t.IsSelected), "a subtitle track selected");
        output.WriteLine($"After subtitle switch: mode={controller.Plan!.Subtitle.Mode} delivery={controller.Plan.Delivery}");

        await controller.SeekAsync(30);
        await WaitUntil(() => controller.SourcePosition is > 29 and < 40, "seek to 30s");
        double stoppedAt = controller.SourcePosition;
        await controller.StopAsync();

        WatchDetail after = await new PlaybackApi(client).GetWatchAsync(movie.ContentId);
        output.WriteLine($"Server resume position after stop: {after.UserData?.PositionSeconds} (stopped at {stoppedAt:0.0})");
        Assert.InRange(after.UserData?.PositionSeconds ?? 0, stoppedAt - 3, stoppedAt + 3);
        Assert.Null(fatal);
    }

    private static string User => Environment.GetEnvironmentVariable("VEYRA_LIVE_USER") ?? "admin";

    private static string Password => Environment.GetEnvironmentVariable("VEYRA_LIVE_PASSWORD") ?? string.Empty;

    private static async Task WaitUntil(Func<bool> condition, string what)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out waiting for {what}.");
            }

            await Task.Delay(100);
        }
    }
}
