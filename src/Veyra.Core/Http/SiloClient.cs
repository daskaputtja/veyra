using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Veyra.Core.Http;

/// <summary>Which credentials a request carries.</summary>
public enum AuthMode
{
    /// <summary>Public call: device/client headers only.</summary>
    None,

    /// <summary>Account bearer token, no profile headers.</summary>
    Account,

    /// <summary>Account bearer token plus the selected profile's <c>X-Profile-Id</c>/<c>X-Profile-Token</c>.</summary>
    Profile,
}

/// <summary>An account session's tokens. <see cref="ExpiresAt"/> is computed on receipt from <c>expires_in</c>.</summary>
public sealed record SessionTokens(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt, TimeSpan Lifetime);

/// <summary>The selected household profile and, for PIN-protected profiles, its verification token.</summary>
public sealed record ProfileProof(string ProfileId, string? ProfileToken);

/// <summary>
/// HTTP client bound to one Silo server origin. Implements the token rules of the official
/// clients: proactive refresh shortly before expiry, one reactive refresh-and-retry on 401,
/// single-flight refresh, and sign-out only when the server refuses a refresh.
/// </summary>
public sealed class SiloClient : IDisposable
{
    private static readonly TimeSpan ProactiveMargin = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan MaxAutoRetryAfter = TimeSpan.FromSeconds(5);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly object _stateLock = new();
    private SessionTokens? _tokens;
    private ProfileProof? _profile;
    private long _generation;

    public SiloClient(Uri baseUri, ClientIdentity identity, HttpMessageHandler? handler = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        ArgumentNullException.ThrowIfNull(identity);
        if (!baseUri.IsAbsoluteUri || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("The server address must be an absolute http(s) URL.", nameof(baseUri));
        }

        BaseUri = new Uri(baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/");
        Origin = new Uri(baseUri.GetLeftPart(UriPartial.Authority) + "/");
        Identity = identity;
        _time = time ?? TimeProvider.System;
        _ownsHttp = true;
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            // Credentials must never follow a redirect to another origin; the client treats 3xx as an error.
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        }, disposeHandler: handler is null)
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    /// <summary>The server base, including any reverse-proxy path prefix, with a trailing slash.</summary>
    public Uri BaseUri { get; }

    /// <summary><c>scheme://host[:port]/</c> of the server; root-relative artwork resolves against it.</summary>
    public Uri Origin { get; }

    public ClientIdentity Identity { get; }

    /// <summary>Raised whenever the stored tokens change (refresh, sign-in, sign-out). Persist them here.</summary>
    public event EventHandler<SessionTokens?>? TokensChanged;

    /// <summary>Raised when the server refused a refresh: the account session is over.</summary>
    public event EventHandler? SessionEnded;

    /// <summary>Raised when the server says the selected profile's PIN proof is no longer valid.</summary>
    public event EventHandler? ProfileProofRejected;

    public SessionTokens? Tokens
    {
        get
        {
            lock (_stateLock)
            {
                return _tokens;
            }
        }
    }

    public ProfileProof? Profile
    {
        get
        {
            lock (_stateLock)
            {
                return _profile;
            }
        }

        set
        {
            lock (_stateLock)
            {
                _profile = value;
            }
        }
    }

    public bool IsSignedIn => Tokens is not null;

    /// <summary>Installs tokens received from login, device sign-in or storage.</summary>
    public void SetTokens(SessionTokens? tokens)
    {
        lock (_stateLock)
        {
            _tokens = tokens;
            _generation++;
            if (tokens is null)
            {
                _profile = null;
            }
        }

        TokensChanged?.Invoke(this, tokens);
    }

    /// <summary>Builds <see cref="SessionTokens"/> from a token pair, timing expiry from now.</summary>
    public SessionTokens CreateTokens(string accessToken, string refreshToken, long expiresInSeconds)
    {
        TimeSpan lifetime = TimeSpan.FromSeconds(Math.Max(0, expiresInSeconds));
        return new SessionTokens(accessToken, refreshToken, _time.GetUtcNow() + lifetime, lifetime);
    }

    /// <summary>Resolves a server-supplied URL: absolute stays as is; root-relative resolves against the origin.</summary>
    public Uri? ResolveUrl(string? urlOrPath)
    {
        if (string.IsNullOrWhiteSpace(urlOrPath))
        {
            return null;
        }

        if (Uri.TryCreate(urlOrPath, UriKind.Absolute, out Uri? absolute) &&
            (absolute.Scheme == Uri.UriSchemeHttps || absolute.Scheme == Uri.UriSchemeHttp))
        {
            return absolute;
        }

        if (urlOrPath.StartsWith('/'))
        {
            return new Uri(Origin.GetLeftPart(UriPartial.Authority) + urlOrPath);
        }

        return Uri.TryCreate(BaseUri, urlOrPath, out Uri? relative) ? relative : null;
    }

    /// <summary>True when <paramref name="uri"/> is on this server's origin (and so may carry credentials).</summary>
    public bool IsTrustedOrigin(Uri uri) =>
        Uri.Compare(uri, Origin, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>Headers a media player must send for stream URLs on this server.</summary>
    public async Task<IReadOnlyDictionary<string, string>> GetMediaHeadersAsync(CancellationToken cancellationToken = default)
    {
        await EnsureFreshAsync(cancellationToken).ConfigureAwait(false);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["User-Agent"] = Identity.UserAgent,
        };
        foreach (KeyValuePair<string, string> h in Identity.ServerHeaders())
        {
            headers[h.Key] = h.Value;
        }

        if (Tokens is { } tokens)
        {
            headers["Authorization"] = "Bearer " + tokens.AccessToken;
        }

        if (Profile is { } profile)
        {
            headers["X-Profile-Id"] = profile.ProfileId;
            if (!string.IsNullOrEmpty(profile.ProfileToken))
            {
                headers["X-Profile-Token"] = profile.ProfileToken;
            }
        }

        return headers;
    }

    public Task<T> GetAsync<T>(string path, AuthMode auth = AuthMode.Profile, CancellationToken cancellationToken = default) =>
        SendAsync<T>(HttpMethod.Get, path, null, auth, singleAttempt: false, cancellationToken);

    public async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, AuthMode auth, bool singleAttempt,
        CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await SendRawAsync(method, path, body, auth, singleAttempt, cancellationToken)
            .ConfigureAwait(false);
        T? value = await response.Content.ReadFromJsonAsync<T>(SiloJson.Options, cancellationToken).ConfigureAwait(false);
        return value ?? throw new SiloApiException("invalid_response", $"The server sent an empty answer for {path}.");
    }

    /// <summary>Sends a request whose success answer has no body (204).</summary>
    public async Task SendAsync(HttpMethod method, string path, object? body, AuthMode auth, bool singleAttempt,
        CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await SendRawAsync(method, path, body, auth, singleAttempt, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Sends a request and returns the successful response; the caller disposes it.</summary>
    public Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, object? body, AuthMode auth,
        bool singleAttempt, CancellationToken cancellationToken = default) =>
        SendRawAsync(method, path, body, auth, singleAttempt, null, cancellationToken);

    /// <summary>As above, with extra request headers (e.g. a room proof).</summary>
    public async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, object? body, AuthMode auth,
        bool singleAttempt, IReadOnlyDictionary<string, string>? extraHeaders, CancellationToken cancellationToken)
    {
        if (auth != AuthMode.None)
        {
            await EnsureFreshAsync(cancellationToken).ConfigureAwait(false);
        }

        string? sentToken = Tokens?.AccessToken;
        HttpResponseMessage response = await SendOnceAsync(method, path, body, auth, cancellationToken, extraHeaders).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.Unauthorized && auth != AuthMode.None && !singleAttempt)
        {
            response.Dispose();
            if (!await RefreshAsync(sentToken, cancellationToken).ConfigureAwait(false))
            {
                throw new SiloApiException(HttpStatusCode.Unauthorized,
                    new SiloProblem { Type = ProblemCodes.SessionExpired, Detail = "Your session has ended. Sign in again." });
            }

            response = await SendOnceAsync(method, path, body, auth, cancellationToken, extraHeaders).ConfigureAwait(false);
        }
        else if (response.StatusCode == HttpStatusCode.ServiceUnavailable && !singleAttempt &&
                 RetryAfter(response) is { } wait && wait <= MaxAutoRetryAfter)
        {
            response.Dispose();
            await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(false);
            response = await SendOnceAsync(method, path, body, auth, cancellationToken, extraHeaders).ConfigureAwait(false);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        SiloApiException error = await ToExceptionAsync(response, cancellationToken).ConfigureAwait(false);
        response.Dispose();
        if (auth == AuthMode.Profile && error.Code == ProblemCodes.ProfileVerificationRequired)
        {
            ProfileProofRejected?.Invoke(this, EventArgs.Empty);
        }

        throw error;
    }

    /// <summary>
    /// Refreshes the session. With <paramref name="failedAccessToken"/>, skips the call when another caller
    /// already refreshed past that token. Returns false when the session could not be refreshed.
    /// </summary>
    public async Task<bool> RefreshAsync(string? failedAccessToken, CancellationToken cancellationToken = default)
    {
        await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SessionTokens? current;
            long generation;
            lock (_stateLock)
            {
                current = _tokens;
                generation = _generation;
            }

            if (current is null)
            {
                return false;
            }

            if (failedAccessToken is not null && current.AccessToken != failedAccessToken)
            {
                return true;
            }

            HttpResponseMessage response;
            try
            {
                response = await SendOnceAsync(HttpMethod.Post, "/api/v2/auth/refresh",
                    new { refresh_token = current.RefreshToken }, AuthMode.None, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                return false;
            }

            using (response)
            {
                if (response.IsSuccessStatusCode)
                {
                    TokenPairWire? pair = await response.Content
                        .ReadFromJsonAsync<TokenPairWire>(SiloJson.Options, cancellationToken).ConfigureAwait(false);
                    if (pair?.AccessToken is null || pair.RefreshToken is null)
                    {
                        return false;
                    }

                    SessionTokens fresh = CreateTokens(pair.AccessToken, pair.RefreshToken, pair.ExpiresIn);
                    lock (_stateLock)
                    {
                        // A sign-out or account switch while the refresh was in flight wins.
                        if (_generation != generation)
                        {
                            return false;
                        }

                        _tokens = fresh;
                        _generation++;
                    }

                    TokensChanged?.Invoke(this, fresh);
                    return true;
                }

                if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    bool ended;
                    lock (_stateLock)
                    {
                        ended = _generation == generation;
                    }

                    if (ended)
                    {
                        SetTokens(null);
                        SessionEnded?.Invoke(this, EventArgs.Empty);
                    }
                }

                // 503 / 5xx: the credential was not judged; keep the session.
                return false;
            }
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }

        _refreshLock.Dispose();
    }

    internal Uri BuildUri(string path)
    {
        if (!path.StartsWith('/'))
        {
            throw new ArgumentException("API paths must start with '/'.", nameof(path));
        }

        return new Uri(BaseUri.AbsoluteUri.TrimEnd('/') + path);
    }

    private async Task EnsureFreshAsync(CancellationToken cancellationToken)
    {
        SessionTokens? tokens = Tokens;
        if (tokens is null || tokens.Lifetime <= TimeSpan.Zero)
        {
            return;
        }

        TimeSpan margin = TimeSpan.FromTicks(Math.Min(ProactiveMargin.Ticks, tokens.Lifetime.Ticks / 2));
        if (tokens.ExpiresAt - _time.GetUtcNow() > margin)
        {
            return;
        }

        await RefreshAsync(tokens.AccessToken, cancellationToken).ConfigureAwait(false);
        if (Tokens is null)
        {
            throw new SiloApiException(HttpStatusCode.Unauthorized,
                new SiloProblem { Type = ProblemCodes.SessionExpired, Detail = "Your session has ended. Sign in again." });
        }
    }

    private async Task<HttpResponseMessage> SendOnceAsync(HttpMethod method, string path, object? body, AuthMode auth,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? extraHeaders = null)
    {
        using var request = new HttpRequestMessage(method, BuildUri(path));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/problem+json"));
        request.Headers.TryAddWithoutValidation("User-Agent", Identity.UserAgent);
        foreach (KeyValuePair<string, string> header in Identity.ServerHeaders())
        {
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (auth != AuthMode.None && Tokens is { } tokens)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        }

        if (auth == AuthMode.Profile && Profile is { } profile)
        {
            request.Headers.TryAddWithoutValidation("X-Profile-Id", profile.ProfileId);
            if (!string.IsNullOrEmpty(profile.ProfileToken))
            {
                request.Headers.TryAddWithoutValidation("X-Profile-Token", profile.ProfileToken);
            }
        }

        foreach (KeyValuePair<string, string> header in extraHeaders ?? new Dictionary<string, string>())
        {
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (body is not null)
        {
            string json = JsonSerializer.Serialize(body, body.GetType(), SiloJson.Options);
            request.Content = new StringContent(json, Encoding.UTF8);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if ((int)response.StatusCode is >= 300 and < 400)
        {
            response.Dispose();
            throw new SiloApiException("redirect_refused",
                "The server redirected the request elsewhere. Check the server address.");
        }

        return response;
    }

    internal static async Task<SiloApiException> ToExceptionAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        SiloProblem? problem = null;
        try
        {
            string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (text.TrimStart().StartsWith('{'))
            {
                problem = JsonSerializer.Deserialize<SiloProblem>(text, SiloJson.Options);
            }
        }
        catch (JsonException)
        {
            problem = null;
        }

        return new SiloApiException(response.StatusCode, problem, RetryAfter(response));
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        RetryConditionHeaderValue? header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta)
        {
            return delta;
        }

        if (header?.Date is { } date)
        {
            TimeSpan wait = date - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    private sealed record TokenPairWire(string? AccessToken, string? RefreshToken, long ExpiresIn);
}

/// <summary>Builds query strings; skips null values; repeats keys for lists.</summary>
public sealed class Query
{
    private readonly List<KeyValuePair<string, string>> _pairs = [];

    public Query Add(string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            _pairs.Add(new(key, value));
        }

        return this;
    }

    public Query Add(string key, int? value) =>
        value is { } v ? Add(key, v.ToString(CultureInfo.InvariantCulture)) : this;

    public Query Add(string key, bool? value) =>
        value is { } v ? Add(key, v ? "true" : "false") : this;

    public Query AddEach(string key, IEnumerable<string>? values)
    {
        foreach (string v in values ?? [])
        {
            Add(key, v);
        }

        return this;
    }

    public string Apply(string path) =>
        _pairs.Count == 0
            ? path
            : path + "?" + string.Join("&", _pairs.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));

    public override string ToString() => Apply(string.Empty);
}
