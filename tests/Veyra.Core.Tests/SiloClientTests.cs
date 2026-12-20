using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Veyra.Core.Auth;
using Veyra.Core.Http;
using Veyra.Core.Models;
using Veyra.Core.Servers;
using Xunit;

namespace Veyra.Core.Tests;

public sealed class SiloClientTests
{
    private static readonly ClientIdentity Identity = new("veyra-test-device", "Test PC", "0.1.0", "10.0.26100", "7", "dev");

    [Fact]
    public async Task SendsIdentityBearerAndProfileHeaders()
    {
        var server = new FakeServer();
        server.On("GET /api/v2/catalog/items/m1", _ => Json(200, """{"content_id":"m1","type":"movie","title":"Heat"}"""));
        using var client = NewClient(server);
        client.SetTokens(client.CreateTokens("access-1", "refresh-1", 3600));
        client.Profile = new ProfileProof("p7", "pvt_abc");

        CatalogItemDetail item = await client.GetAsync<CatalogItemDetail>("/api/v2/catalog/items/m1");

        Assert.Equal("Heat", item.Title);
        HttpRequestMessage sent = server.Requests.Single();
        Assert.Equal("Bearer access-1", sent.Headers.Authorization!.ToString());
        Assert.Equal("p7", Header(sent, "X-Profile-Id"));
        Assert.Equal("pvt_abc", Header(sent, "X-Profile-Token"));
        Assert.Equal("veyra-test-device", Header(sent, "X-Silo-Device-Id"));
        Assert.Equal("Veyra", Header(sent, "X-Silo-Client"));
        Assert.Equal("desktop", Header(sent, "X-Silo-Client-Family"));
        Assert.StartsWith("Veyra/0.1.0 (build 7; dev; Windows 10.0.26100; Test PC)", Header(sent, "User-Agent"));
    }

    [Fact]
    public async Task AccountCallsOmitProfileHeaders()
    {
        var server = new FakeServer();
        server.On("GET /api/v2/profiles", _ => Json(200, """{"items":[]}"""));
        using var client = NewClient(server);
        client.SetTokens(client.CreateTokens("a", "r", 3600));
        client.Profile = new ProfileProof("p7", "pvt");

        await new AuthService(client).ListProfilesAsync();

        Assert.Null(Header(server.Requests.Single(), "X-Profile-Id"));
    }

    [Fact]
    public async Task RefreshesOnceAndRetriesAfter401()
    {
        var server = new FakeServer();
        int calls = 0;
        server.On("GET /api/v2/account/me", req =>
            Interlocked.Increment(ref calls) == 1
                ? Problem(401, "token_refresh_required")
                : Json(200, """{"id":"u1","username":"kap","role":"admin","download_allowed":true,"password_change_required":false}"""));
        server.On("POST /api/v2/auth/refresh", _ => Json(200, """{"access_token":"access-2","refresh_token":"refresh-2","expires_in":28800}"""));
        using var client = NewClient(server);
        client.SetTokens(client.CreateTokens("access-1", "refresh-1", 28800));
        SessionTokens? persisted = null;
        client.TokensChanged += (_, t) => persisted = t;

        Account me = await new AuthService(client).GetAccountAsync();

        Assert.True(me.IsAdmin);
        Assert.Equal("access-2", client.Tokens!.AccessToken);
        Assert.Equal("refresh-2", persisted!.RefreshToken);
        Assert.Equal("Bearer access-2", server.Requests.Last().Headers.Authorization!.ToString());
        string refreshBody = server.Bodies.Single(b => b.Contains("refresh_token", StringComparison.Ordinal));
        Assert.Equal("""{"refresh_token":"refresh-1"}""", refreshBody);
        Assert.Null(server.Requests.Single(r => r.RequestUri!.AbsolutePath.EndsWith("/refresh", StringComparison.Ordinal)).Headers.Authorization);
    }

    [Fact]
    public async Task ParallelUnauthorizedRequestsShareOneRefresh()
    {
        var server = new FakeServer();
        server.On("GET /api/v2/user/libraries", req =>
            req.Headers.Authorization!.Parameter == "old" ? Problem(401, "invalid_token") : Json(200, """{"items":[]}"""));
        int refreshes = 0;
        server.On("POST /api/v2/auth/refresh", _ =>
        {
            Interlocked.Increment(ref refreshes);
            Thread.Sleep(50);
            return Json(200, """{"access_token":"new","refresh_token":"r2","expires_in":3600}""");
        });
        using var client = NewClient(server);
        client.SetTokens(client.CreateTokens("old", "r1", 3600));

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            client.GetAsync<UserLibraryCollection>("/api/v2/user/libraries")));

        Assert.Equal(1, refreshes);
    }

    [Fact]
    public async Task RefusedRefreshEndsSessionAndClearsTokens()
    {
        var server = new FakeServer();
        server.On("GET /api/v2/account/me", _ => Problem(401, "invalid_token"));
        server.On("POST /api/v2/auth/refresh", _ => Problem(401, "session_expired"));
        using var client = NewClient(server);
        client.SetTokens(client.CreateTokens("a", "r", 3600));
        client.Profile = new ProfileProof("p1", null);
        bool ended = false;
        client.SessionEnded += (_, _) => ended = true;

        var ex = await Assert.ThrowsAsync<SiloApiException>(() => new AuthService(client).GetAccountAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, ex.Status);
        Assert.True(ended);
        Assert.Null(client.Tokens);
        Assert.Null(client.Profile);
    }

    [Fact]
    public async Task UnavailableRefreshKeepsSession()
    {
        var server = new FakeServer();
        server.On("GET /api/v2/account/me", _ => Problem(401, "invalid_token"));
        server.On("POST /api/v2/auth/refresh", _ => Problem(503, "provider_unavailable"));
        using var client = NewClient(server);
        client.SetTokens(client.CreateTokens("a", "r", 3600));

        await Assert.ThrowsAsync<SiloApiException>(() => new AuthService(client).GetAccountAsync());

        Assert.NotNull(client.Tokens);
    }

    [Fact]
    public async Task RefreshesProactivelyBeforeExpiry()
    {
        var time = new ManualTime(DateTimeOffset.Parse("2026-12-20T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var server = new FakeServer();
        server.On("POST /api/v2/auth/refresh", _ => Json(200, """{"access_token":"fresh","refresh_token":"r2","expires_in":28800}"""));
        server.On("GET /api/v2/user/libraries", _ => Json(200, """{"items":[]}"""));
        using var client = new SiloClient(new Uri("https://silo.test/"), Identity, server, time);
        client.SetTokens(client.CreateTokens("stale", "r1", 28800));

        time.Advance(TimeSpan.FromHours(8) - TimeSpan.FromSeconds(30));
        await client.GetAsync<UserLibraryCollection>("/api/v2/user/libraries");

        Assert.Equal(2, server.Requests.Count);
        Assert.Equal("Bearer fresh", server.Requests[1].Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task LoginIsSingleAttemptAndMapsWrongPassword()
    {
        var server = new FakeServer();
        server.On("POST /api/v2/auth/login", _ => Problem(401, "invalid_token", "Invalid username or password."));
        using var client = NewClient(server);

        var ex = await Assert.ThrowsAsync<SiloApiException>(() => new AuthService(client).LoginAsync("kap", "wrong"));

        Assert.Equal("invalid_token", ex.Code);
        Assert.Equal("Invalid username or password.", ex.UserMessage);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task LoginStoresTokensAndOmitsNullOptionalMembers()
    {
        var server = new FakeServer();
        server.On("POST /api/v2/auth/login", _ => Json(200,
            """{"access_token":"a","refresh_token":"r","expires_in":28800,"user":{"id":"u","username":"kap","role":"user","download_allowed":false,"password_change_required":false}}"""));
        using var client = NewClient(server);

        Account account = await new AuthService(client).LoginAsync(" kap ", "secret");

        Assert.Equal("kap", account.Username);
        Assert.Equal("a", client.Tokens!.AccessToken);
        Assert.Equal("""{"username":"kap","password":"secret"}""", server.Bodies.Single());
    }

    [Fact]
    public async Task ProfileProofRejectionIsSignalled()
    {
        var server = new FakeServer();
        server.On("GET /api/v2/home/sections", _ => Problem(403, "profile_verification_required"));
        using var client = NewClient(server);
        client.SetTokens(client.CreateTokens("a", "r", 3600));
        client.Profile = new ProfileProof("p1", "pvt");
        bool rejected = false;
        client.ProfileProofRejected += (_, _) => rejected = true;

        await Assert.ThrowsAsync<SiloApiException>(() => client.GetAsync<SectionCollection>("/api/v2/home/sections"));

        Assert.True(rejected);
    }

    [Fact]
    public async Task DeviceLoginPollsUntilApprovedAndInstallsTokens()
    {
        var server = new FakeServer();
        int polls = 0;
        server.On("POST /api/v2/auth/device/poll", _ => Interlocked.Increment(ref polls) switch
        {
            1 => Json(200, """{"status":"pending","poll_after":0,"opened":true}"""),
            _ => Json(200, """{"status":"approved","profile_id":"","profile_token":"","tokens":{"access_token":"dev-a","refresh_token":"dev-r","expires_in":28800}}"""),
        });
        using var client = NewClient(server);
        var start = new DeviceLoginStart("dc", "4821-7730", "https://silo.test/activate", "https://silo.test/activate?code=48217730",
            DateTimeOffset.UtcNow.AddMinutes(15), 900, 0);
        bool opened = false;

        DeviceLoginOutcome outcome = await new AuthService(client).WaitForDeviceLoginAsync(start, () => opened = true);

        Assert.Equal(DeviceLoginOutcome.Approved, outcome);
        Assert.True(opened);
        Assert.Equal("dev-a", client.Tokens!.AccessToken);
        Assert.Null(client.Profile);
        Assert.Equal("4821 7730", start.DisplayCode);
    }

    [Fact]
    public async Task RefusesRedirects()
    {
        var server = new FakeServer();
        server.On("GET /api/v2/user/libraries", _ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.Found);
            r.Headers.Location = new Uri("https://evil.test/");
            return r;
        });
        using var client = NewClient(server);
        client.SetTokens(client.CreateTokens("a", "r", 3600));

        var ex = await Assert.ThrowsAsync<SiloApiException>(() => client.GetAsync<UserLibraryCollection>("/api/v2/user/libraries"));
        Assert.Equal("redirect_refused", ex.Code);
    }

    [Fact]
    public void ResolvesServerUrlsAgainstOrigin()
    {
        using var client = new SiloClient(new Uri("https://host.test/silo"), Identity, new FakeServer());
        Assert.Equal("https://host.test/silo/", client.BaseUri.AbsoluteUri);
        Assert.Equal("https://host.test/silo/api/v2/artwork/k?exp=1&sig=x",
            client.ResolveUrl("/silo/api/v2/artwork/k?exp=1&sig=x")!.AbsoluteUri);
        Assert.Equal("https://image.tmdb.org/t/p/w500/a.jpg", client.ResolveUrl("https://image.tmdb.org/t/p/w500/a.jpg")!.AbsoluteUri);
        Assert.Null(client.ResolveUrl(""));
        Assert.True(client.IsTrustedOrigin(new Uri("https://HOST.test/x")));
        Assert.False(client.IsTrustedOrigin(new Uri("https://cdn.test/x")));
    }

    [Theory]
    [InlineData("silo.local", new[] { "https://silo.local/", "http://silo.local/", "http://silo.local:8090/" })]
    [InlineData("http://10.0.0.5:8090", new[] { "http://10.0.0.5:8090/" })]
    [InlineData("media.example.com/silo/", new[] { "https://media.example.com/silo/", "http://media.example.com/silo/", "http://media.example.com:8090/silo/" })]
    [InlineData("192.168.1.2:32400", new[] { "https://192.168.1.2:32400/", "http://192.168.1.2:32400/" })]
    [InlineData("", new string[0])]
    [InlineData("ftp://x", new string[0])]
    public void BuildsServerCandidates(string input, string[] expected) =>
        Assert.Equal(expected, ServerConnector.BuildCandidates(input).Select(u => u.AbsoluteUri));

    private static SiloClient NewClient(FakeServer server) => new(new Uri("https://silo.test/"), Identity, server);

    private static string? Header(HttpRequestMessage request, string name) =>
        request.Headers.TryGetValues(name, out var values) ? string.Join(name == "User-Agent" ? " " : ",", values) : null;

    private static HttpResponseMessage Json(int status, string json) =>
        new((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Problem(int status, string code, string? detail = null) =>
        new((HttpStatusCode)status)
        {
            Content = new StringContent(
                $$"""{"type":"https://siloserver.org/docs/api/v2/problems/{{code}}","title":"t","status":{{status}},"detail":"{{detail ?? code}}"}""",
                Encoding.UTF8, "application/problem+json"),
        };
}

/// <summary>A scripted Silo stand-in: routes "METHOD /path" to handlers and records requests.</summary>
internal sealed class FakeServer : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _routes = new();
    private readonly object _lock = new();

    public List<HttpRequestMessage> Requests { get; } = [];

    public List<string> Bodies { get; } = [];

    public void On(string route, Func<HttpRequestMessage, HttpResponseMessage> handler) => _routes[route] = handler;

    public List<string> Routes { get; } = [];

    private readonly Dictionary<string, string> _lastBodyByRoute = [];

    public string BodyFor(string route)
    {
        lock (_lock)
        {
            return _lastBodyByRoute[route];
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Snapshot headers now: the client disposes the request after sending.
        var copy = new HttpRequestMessage(request.Method, request.RequestUri);
        foreach (var h in request.Headers)
        {
            copy.Headers.TryAddWithoutValidation(h.Key, h.Value);
        }

        string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        string routeKey = $"{request.Method} {request.RequestUri!.AbsolutePath}";
        lock (_lock)
        {
            Routes.Add(routeKey);
            if (body is not null)
            {
                _lastBodyByRoute[routeKey] = body;
            }

            Requests.Add(copy);
            if (body is not null)
            {
                Bodies.Add(body);
            }
        }

        string key = $"{request.Method} {request.RequestUri!.AbsolutePath}";
        return _routes.TryGetValue(key, out var handler)
            ? handler(copy)
            : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("no route " + key) };
    }
}

internal sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
