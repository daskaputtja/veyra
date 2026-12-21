using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Veyra.Core.Http;
using Veyra.Core.Realtime;
using Veyra.Presentation.Services;
using Veyra.Presentation.ViewModels;
using Xunit;

namespace Veyra.Core.Tests;

public sealed class RealtimeTests
{
    private static readonly ClientIdentity Identity = new("veyra-test-device", "Test PC", "0.1.0", "10.0.26100", "7", "dev");

    private static readonly RealtimeTiming Fast = new()
    {
        InitialBackoff = TimeSpan.FromMilliseconds(5),
        MaxBackoff = TimeSpan.FromMilliseconds(20),
        AfterCredentialInvalid = TimeSpan.FromMilliseconds(5),
        AfterAuthorityUnavailable = TimeSpan.FromMilliseconds(5),
    };

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    // ---- which events refresh Home ------------------------------------------------------------

    [Theory]
    [InlineData("user_state", "user_state.changed", """{"change":"progress","playback_stopped":true}""", 600)]
    [InlineData("user_state", "user_state.changed", """{"change":"progress"}""", 30_000)]
    [InlineData("user_state", "user_state.changed", """{"change":"watched","played":true}""", 1000)]
    [InlineData("user_state", "user_state.changed", """{"change":"favorite","is_favorite":true}""", 1000)]
    [InlineData("user_state", "user_state.changed", """{"change":"home_dismissal"}""", 1000)]
    [InlineData("user_state", "user_state.changed", """{"change":"download"}""", -1)]
    [InlineData("user_state", "something.else", """{"change":"watched"}""", -1)]
    [InlineData("catalog", "library.item_added", """{"library_id":"3","new":4}""", 3000)]
    [InlineData("catalog", "catalog.item.changed", """{"content_id":"m1","change":"added"}""", 3000)]
    [InlineData("catalog", "catalog.item.changed", """{"content_id":"m1","change":"metadata_updated"}""", 15_000)]
    [InlineData("catalog", "catalog.library.changed", """{"library_id":"3"}""", 15_000)]
    [InlineData("catalog", "metadata.updated", """{"content_id":"m1"}""", -1)]
    [InlineData("jobs", "job.completed", "{}", -1)]
    public void HomeRefreshDelays(string channel, string name, string data, int expectedMs)
    {
        TimeSpan? delay = HomeRefreshRules.DelayFor(new RealtimeEvent(channel, name, JsonDocument.Parse(data).RootElement.Clone()));

        Assert.Equal(expectedMs < 0 ? null : TimeSpan.FromMilliseconds(expectedMs), delay);
    }

    [Fact]
    public void ScheduleOnlyMovesEarlier()
    {
        var schedule = new RefreshSchedule();
        var t0 = new DateTimeOffset(2026, 12, 21, 4, 0, 0, TimeSpan.Zero);

        Assert.True(schedule.Request(t0, TimeSpan.FromSeconds(30)));
        Assert.False(schedule.Request(t0.AddSeconds(10), TimeSpan.FromSeconds(30))); // a heartbeat doesn't postpone it
        Assert.Equal(t0.AddSeconds(30), schedule.DueAt);
        Assert.True(schedule.Request(t0.AddSeconds(11), TimeSpan.FromMilliseconds(600))); // a stop brings it forward
        Assert.False(schedule.TryTake(t0.AddSeconds(11)));
        Assert.True(schedule.TryTake(t0.AddSeconds(12)));
        Assert.Null(schedule.DueAt);
        Assert.False(schedule.TryTake(t0.AddSeconds(60)));
    }

    [Fact]
    public void BackoffFollowsSiloWebRules()
    {
        RealtimeTiming t = RealtimeTiming.Default;
        Assert.Equal(TimeSpan.FromSeconds(1), EventsConnection.Backoff(1, null, t, 0));
        Assert.Equal(TimeSpan.FromSeconds(0.5), EventsConnection.Backoff(1, null, t, 1));
        Assert.Equal(TimeSpan.FromSeconds(8), EventsConnection.Backoff(4, null, t, 0));
        Assert.Equal(TimeSpan.FromSeconds(30), EventsConnection.Backoff(50, null, t, 0));
        Assert.Equal(TimeSpan.FromSeconds(20), EventsConnection.Backoff(1, TimeSpan.FromSeconds(20), t, 0));
        Assert.Equal(TimeSpan.FromSeconds(60), EventsConnection.Backoff(1, TimeSpan.FromMinutes(10), t, 0));
    }

    // ---- the connection -----------------------------------------------------------------------

    [Fact]
    public async Task MintsWithProfileConnectsWithTicketAndDeliversEvents()
    {
        var server = TicketServer();
        var transport = new ScriptedTransport();
        transport.Script(Hello, Subscribed("user_state", "catalog"),
            Event("user_state", "user_state.changed", """{"profile_id":"p7","content_id":"e1","change":"progress","playback_stopped":true}"""));
        using SiloClient client = SignedIn(server);
        await using var connection = new EventsConnection(client, HomeRefreshRules.Channels, transport, Fast);
        var events = new BlockingCollection<RealtimeEvent>();
        connection.EventReceived += (_, e) => events.Add(e);

        connection.Start();

        Assert.True(events.TryTake(out RealtimeEvent? e, Wait));
        Assert.Equal("user_state", e!.Channel);
        Assert.Equal("e1", e.Text("content_id"));
        Assert.True(e.Flag("playback_stopped"));
        Assert.True(connection.IsLive);

        HttpRequestMessage mint = server.Requests.Single();
        Assert.Equal(HttpMethod.Post, mint.Method);
        Assert.Equal("/api/v2/events/ws-ticket", mint.RequestUri!.AbsolutePath);
        Assert.Equal("p7", mint.Headers.GetValues("X-Profile-Id").Single());
        Assert.Equal("Bearer access-1", mint.Headers.Authorization!.ToString());

        Connect connect = transport.Connects.Single();
        Assert.Equal("wss://silo.test/api/v2/events/ws?channels=user_state,catalog", connect.Uri.AbsoluteUri);
        Assert.Equal(["silo.events.v2", "silo.ticket.t1"], connect.SubProtocols);
        Assert.DoesNotContain("t1", connect.Uri.AbsoluteUri, StringComparison.Ordinal); // never in the URL
    }

    [Fact]
    public async Task RotationReconnectsWithFreshTicketWithoutResync()
    {
        var server = TicketServer();
        var transport = new ScriptedTransport();
        transport.Script(Hello, Subscribed("user_state"), Close(RealtimeCloseCodes.LifetimeEnded));
        transport.Script(Hello, Subscribed("user_state"));
        using SiloClient client = SignedIn(server);
        await using var connection = new EventsConnection(client, ["user_state"], transport, Fast);
        int resyncs = 0;
        connection.ResyncNeeded += (_, _) => Interlocked.Increment(ref resyncs);

        connection.Start();

        await Until(() => transport.Connects.Count == 2 && connection.IsLive);
        Assert.Equal(["silo.events.v2", "silo.ticket.t2"], transport.Connects[1].SubProtocols);
        Assert.Equal(0, resyncs);
    }

    [Theory]
    [InlineData(1006)]
    [InlineData(RealtimeCloseCodes.AccessChanged)]
    [InlineData(RealtimeCloseCodes.AuthorityUnavailable)]
    public async Task DropAsksForResyncOnceBackOnline(int closeCode)
    {
        var server = TicketServer();
        var transport = new ScriptedTransport();
        transport.Script(Hello, Subscribed("user_state"), Close(closeCode));
        transport.Script(Hello, Subscribed("user_state"));
        using SiloClient client = SignedIn(server);
        await using var connection = new EventsConnection(client, ["user_state"], transport, Fast);
        var resynced = new TaskCompletionSource();
        connection.ResyncNeeded += (_, _) => resynced.TrySetResult();

        connection.Start();

        await resynced.Task.WaitAsync(Wait);
        Assert.Equal(2, transport.Connects.Count);
        Assert.True(connection.IsLive);
    }

    [Fact]
    public async Task OldServerWithoutEventsGivesUp()
    {
        var server = new FakeServer(); // no ticket route: 404
        var transport = new ScriptedTransport();
        using SiloClient client = SignedIn(server);
        await using var connection = new EventsConnection(client, ["user_state"], transport, Fast);
        var gaveUp = new TaskCompletionSource<string>();
        connection.Unavailable += (_, why) => gaveUp.TrySetResult(why);

        connection.Start();

        Assert.Contains("live updates", await gaveUp.Task.WaitAsync(Wait), StringComparison.Ordinal);
        Assert.Empty(transport.Connects);
        Assert.True(connection.IsUnavailable);
    }

    [Fact]
    public async Task UnavailableMintIsRetriedNotAbandoned()
    {
        var server = new FakeServer();
        int calls = 0;
        server.On("POST /api/v2/events/ws-ticket", _ => Interlocked.Increment(ref calls) == 1
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}", Encoding.UTF8, "application/problem+json") }
            : TicketJson("t" + calls));
        var transport = new ScriptedTransport();
        transport.Script(Hello, Subscribed("user_state"));
        using SiloClient client = SignedIn(server);
        await using var connection = new EventsConnection(client, ["user_state"], transport, Fast);

        connection.Start();

        await Until(() => connection.IsLive);
        Assert.Equal(["silo.events.v2", "silo.ticket.t2"], transport.Connects.Single().SubProtocols);
    }

    [Fact]
    public async Task NoAcceptedChannelsGivesUp()
    {
        var server = TicketServer();
        var transport = new ScriptedTransport();
        transport.Script(Hello, """{"type":"subscribed","channels":[],"rejected":[{"channel":"user_state","code":"forbidden","message":"no"}]}""");
        using SiloClient client = SignedIn(server);
        await using var connection = new EventsConnection(client, ["user_state"], transport, Fast);
        var gaveUp = new TaskCompletionSource<string>();
        connection.Unavailable += (_, why) => gaveUp.TrySetResult(why);

        connection.Start();

        await gaveUp.Task.WaitAsync(Wait);
        Assert.False(connection.IsLive);
        Assert.Single(transport.Connects);
    }

    [Fact]
    public async Task RevokedSessionStopsReconnecting()
    {
        var server = TicketServer();
        server.On("POST /api/v2/auth/refresh", _ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("""{"type":"https://silo.dev/problems/session_expired","status":401}""", Encoding.UTF8, "application/problem+json"),
        });
        var transport = new ScriptedTransport();
        transport.Script(Hello, Subscribed("user_state"), Close(RealtimeCloseCodes.CredentialInvalid));
        using SiloClient client = SignedIn(server);
        await using var connection = new EventsConnection(client, ["user_state"], transport, Fast);
        var gaveUp = new TaskCompletionSource<string>();
        connection.Unavailable += (_, why) => gaveUp.TrySetResult(why);

        connection.Start();

        await gaveUp.Task.WaitAsync(Wait);
        Assert.Single(transport.Connects);
    }

    [Fact]
    public async Task IgnoresJunkAndUnknownFrames()
    {
        var server = TicketServer();
        var transport = new ScriptedTransport();
        transport.Script("not json", "[1,2]", """{"type":42}""", """{"type":"snapshot","channel":"catalog","data":null}""", Hello,
            """{"type":"error","code":"bad_request","message":"x"}""", Subscribed("catalog"),
            Event("catalog", "library.item_added", """{"library_id":"3","new":2}"""));
        using SiloClient client = SignedIn(server);
        await using var connection = new EventsConnection(client, ["catalog"], transport, Fast);
        var events = new BlockingCollection<RealtimeEvent>();
        connection.EventReceived += (_, e) => events.Add(e);

        connection.Start();

        Assert.True(events.TryTake(out RealtimeEvent? e, Wait));
        Assert.Equal("library.item_added", e!.Name);
    }

    // ---- Home's live updates ------------------------------------------------------------------

    [Fact]
    public async Task PlaybackStopRefreshesHomePromptly()
    {
        var server = TicketServer();
        var transport = new ScriptedTransport();
        transport.Script(Hello, Subscribed("user_state", "catalog"),
            Event("user_state", "user_state.changed", """{"profile_id":"p7","content_id":"e1","change":"progress"}"""),
            Event("user_state", "user_state.changed", """{"profile_id":"p7","content_id":"e1","change":"progress","playback_stopped":true}"""));
        using SiloClient client = SignedIn(server);
        using var live = new LiveUpdates(c => new EventsConnection(c, HomeRefreshRules.Channels, transport, Fast));
        var changed = new TaskCompletionSource();
        live.HomeChanged += (_, _) => changed.TrySetResult();
        long before = live.HomeVersion;

        live.Start(client);

        // The heartbeat alone would wait 30 s; the stop brings the re-read forward to 600 ms.
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(before + 1, live.HomeVersion);
        await Task.Delay(1000);
        Assert.Equal(before + 1, live.HomeVersion); // one re-read for the pair, not two
    }

    [Fact]
    public async Task StoppedLiveUpdatesIgnoreTheOldConnection()
    {
        var server = TicketServer();
        var transport = new ScriptedTransport();
        transport.Script(Hello, Subscribed("user_state"));
        using SiloClient client = SignedIn(server);
        using var live = new LiveUpdates(c => new EventsConnection(c, HomeRefreshRules.Channels, transport, Fast));
        int changes = 0;
        live.HomeChanged += (_, _) => Interlocked.Increment(ref changes);

        live.Start(client);
        await Until(() => live.IsLive);
        live.Stop();
        transport.Push(Event("user_state", "user_state.changed", """{"change":"watched"}"""));
        await Task.Delay(1500);

        Assert.Equal(0, changes);
        Assert.False(live.IsLive);
    }

    // ---- reconciling rows ---------------------------------------------------------------------

    [Fact]
    public void ReconcileKeepsUnchangedRowsAndReplacesChangedOnes()
    {
        var a = new Row("cw", "1");
        var b = new Row("new", "1");
        var c = new Row("gone", "1");
        var rows = new ObservableCollection<Row>([a, b, c]);
        var changes = new List<string>();
        rows.CollectionChanged += (_, e) => changes.Add(e.Action.ToString());

        var a2 = new Row("cw", "2");
        var d = new Row("fresh", "1");
        Reconcile.ById(rows, [d, new Row("new", "1"), a2], r => r.Id, r => r.Sig);

        Assert.Equal(["fresh", "new", "cw"], rows.Select(r => r.Id));
        Assert.Same(b, rows[1]);   // unchanged: same instance, its control keeps its state
        Assert.Same(a2, rows[2]);  // progress changed: replaced
        Assert.DoesNotContain(c, rows);
        Assert.DoesNotContain("Reset", changes);
    }

    [Fact]
    public void ReconcileWithIdenticalDataChangesNothing()
    {
        var rows = new ObservableCollection<Row>([new Row("a", "1"), new Row("b", "1")]);
        int changes = 0;
        rows.CollectionChanged += (_, _) => changes++;

        Reconcile.ById(rows, [new Row("a", "1"), new Row("b", "1")], r => r.Id, r => r.Sig);

        Assert.Equal(0, changes);
    }

    private sealed record Row(string Id, string Sig);

    // ---- helpers ------------------------------------------------------------------------------

    private const string Hello = """{"type":"hello","schema_version":1,"connection_id":"c1","available_channels":["catalog","user_state"],"required_action":"none"}""";

    private static string Subscribed(params string[] channels) =>
        JsonSerializer.Serialize(new { type = "subscribed", channels });

    private static string Event(string channel, string name, string data) =>
        $$"""{"type":"event","channel":"{{channel}}","event":"{{name}}","event_id":"01J","timestamp":"2026-12-21T04:00:00Z","data":{{data}}}""";

    private static EventsFrame Close(int code) => EventsFrame.Close(code);

    private static FakeServer TicketServer()
    {
        var server = new FakeServer();
        int n = 0;
        server.On("POST /api/v2/events/ws-ticket", _ => TicketJson("t" + Interlocked.Increment(ref n)));
        return server;
    }

    private static HttpResponseMessage TicketJson(string ticket) => new(HttpStatusCode.OK)
    {
        Content = new StringContent($$"""{"ticket":"{{ticket}}","expires_in":30,"max_connection_seconds":300,"protocol":"silo.events.v2"}""",
            Encoding.UTF8, "application/json"),
    };

    private static SiloClient SignedIn(FakeServer server)
    {
        var client = new SiloClient(new Uri("https://silo.test/"), Identity, server);
        client.SetTokens(client.CreateTokens("access-1", "refresh-1", 3600));
        client.Profile = new ProfileProof("p7", null);
        return client;
    }

    private static async Task Until(Func<bool> condition)
    {
        DateTime end = DateTime.UtcNow + Wait;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < end, "timed out");
            await Task.Delay(10);
        }
    }

    private sealed record Connect(Uri Uri, IReadOnlyList<string> SubProtocols);

    /// <summary>Each connect plays the next script; a script that runs out stays open until cancelled or pushed to.</summary>
#pragma warning disable CA1001 // The scripted sockets hold nothing to release.
    private sealed class ScriptedTransport : IEventsTransport
    {
        private readonly ConcurrentQueue<object[]> _scripts = new();
        private ScriptedSocket? _last;

        public List<Connect> Connects { get; } = [];

        public void Script(params object[] frames) => _scripts.Enqueue(frames);

        /// <summary>Sends a frame on the most recent socket.</summary>
        public void Push(string frame) => _last?.Push(EventsFrame.Message(frame));

        public Task<IEventsSocket> ConnectAsync(Uri uri, IReadOnlyList<string> subProtocols, string userAgent, CancellationToken cancellationToken)
        {
            lock (Connects)
            {
                Connects.Add(new Connect(uri, subProtocols.ToList()));
            }

            if (!_scripts.TryDequeue(out object[]? frames))
            {
                throw new System.Net.WebSockets.WebSocketException("no script");
            }

            _last = new ScriptedSocket(frames.Select(f => f is EventsFrame ef ? ef : EventsFrame.Message((string)f)));
            return Task.FromResult<IEventsSocket>(_last);
        }
    }

#pragma warning restore CA1001

    private sealed class ScriptedSocket : IEventsSocket
    {
        private readonly Channel<EventsFrame> _frames = Channel.CreateUnbounded<EventsFrame>();

        public ScriptedSocket(IEnumerable<EventsFrame> frames)
        {
            foreach (EventsFrame f in frames)
            {
                _frames.Writer.TryWrite(f);
            }
        }

        public string? SubProtocol => EventsConnection.Protocol;

        public void Push(EventsFrame frame) => _frames.Writer.TryWrite(frame);

        public async Task<EventsFrame> ReceiveAsync(CancellationToken cancellationToken) =>
            await _frames.Reader.ReadAsync(cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
