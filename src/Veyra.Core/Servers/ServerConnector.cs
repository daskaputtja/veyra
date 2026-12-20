using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Veyra.Core.Http;
using Veyra.Core.Models;

namespace Veyra.Core.Servers;

/// <summary>Result of trying to reach a server the user typed or picked.</summary>
public sealed record ServerConnection(Uri BaseUri, string ServerId, string Name, bool NeedsSetup, string? ServerVersion)
{
    public bool IsCleartext => BaseUri.Scheme == Uri.UriSchemeHttp;

    /// <summary>The web setup wizard, for servers that have no administrator yet.</summary>
    public Uri SetupUri => new(BaseUri, "setup");
}

public enum ServerConnectFailure
{
    InvalidAddress,
    Unreachable,
    JellyfinCompatAddress,
    ServerTooOld,
    NotSilo,
}

public sealed class ServerConnectException(ServerConnectFailure failure, string message) : Exception(message)
{
    public ServerConnectFailure Failure { get; } = failure;
}

/// <summary>
/// Turns a typed address into a verified Silo server: builds candidate URLs (https first, then
/// http, then the default port 8090), probes <c>/api/v2/system/info</c>, and reads identity and name.
/// </summary>
public sealed class ServerConnector(ClientIdentity identity, HttpMessageHandler? handler = null) : IDisposable
{
    public const int DefaultPort = 8090;

    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false }, handler is null)
    {
        Timeout = TimeSpan.FromSeconds(8),
    };

    public void Dispose() => _http.Dispose();

    /// <summary>Candidate base URLs to try, in order.</summary>
    public static IReadOnlyList<Uri> BuildCandidates(string input)
    {
        string text = (input ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return [];
        }

        bool typedScheme = text.Contains("://", StringComparison.Ordinal);
        if (!Uri.TryCreate(typedScheme ? text : "https://" + text, UriKind.Absolute, out Uri? parsed) ||
            string.IsNullOrEmpty(parsed.Host) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            return [];
        }

        string path = parsed.AbsolutePath.TrimEnd('/');
        bool explicitPort = !parsed.IsDefaultPort;
        string host = parsed.HostNameType == UriHostNameType.IPv6 ? $"[{parsed.DnsSafeHost}]" : parsed.Host;
        string portPart = explicitPort ? $":{parsed.Port}" : string.Empty;

        var candidates = new List<Uri>();
        string[] schemes = typedScheme ? [parsed.Scheme] : [Uri.UriSchemeHttps, Uri.UriSchemeHttp];
        foreach (string scheme in schemes)
        {
            candidates.Add(new Uri($"{scheme}://{host}{portPart}{path}/"));
        }

        if (!typedScheme && !explicitPort)
        {
            candidates.Add(new Uri($"http://{host}:{DefaultPort}{path}/"));
        }

        return candidates;
    }

    public async Task<ServerConnection> ConnectAsync(string input, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<Uri> candidates = BuildCandidates(input);
        if (candidates.Count == 0)
        {
            throw new ServerConnectException(ServerConnectFailure.InvalidAddress, "That doesn't look like a server address.");
        }

        ServerConnectException? last = null;
        foreach (Uri candidate in candidates)
        {
            try
            {
                return await ProbeAsync(candidate, cancellationToken).ConfigureAwait(false);
            }
            catch (ServerConnectException ex) when (ex.Failure is ServerConnectFailure.Unreachable or ServerConnectFailure.NotSilo)
            {
                last = ex;
            }
        }

        throw last ?? new ServerConnectException(ServerConnectFailure.Unreachable, "Server unreachable.");
    }

    /// <summary>Verifies one exact base URL.</summary>
    public async Task<ServerConnection> ProbeAsync(Uri baseUri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        string root = baseUri.AbsoluteUri.TrimEnd('/');

        SystemInfo info;
        using (HttpResponseMessage response = await GetAsync(root + "/api/v2/system/info", cancellationToken).ConfigureAwait(false))
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (body.Contains(ProblemCodes.JellyfinCompatEndpoint, StringComparison.Ordinal))
                {
                    throw new ServerConnectException(ServerConnectFailure.JellyfinCompatAddress,
                        "That's Silo's Jellyfin-compatible address. Use the main Silo address instead.");
                }

                if (body.Trim() == "404 page not found")
                {
                    throw new ServerConnectException(ServerConnectFailure.ServerTooOld,
                        "This Silo server needs to be updated before Veyra can connect.");
                }

                throw new ServerConnectException(ServerConnectFailure.NotSilo, "No Silo server answered at that address.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new ServerConnectException(ServerConnectFailure.NotSilo,
                    $"The server answered {(int)response.StatusCode}.");
            }

            try
            {
                info = await response.Content.ReadFromJsonAsync<SystemInfo>(SiloJson.Options, cancellationToken).ConfigureAwait(false)
                       ?? throw new JsonException("empty");
            }
            catch (JsonException)
            {
                throw new ServerConnectException(ServerConnectFailure.NotSilo, "No Silo server answered at that address.");
            }
        }

        if (info.ApiMajor != 2)
        {
            throw new ServerConnectException(ServerConnectFailure.ServerTooOld,
                $"This server speaks API version {info.ApiMajor}; Veyra needs version 2.");
        }

        SetupStatus setup = await GetJsonAsync<SetupStatus>(root + "/api/v2/system/setup", cancellationToken).ConfigureAwait(false)
                            ?? new SetupStatus(false, true);
        ServerIdentity? serverIdentity = await GetJsonAsync<ServerIdentity>(root + "/api/v2/system/identity", cancellationToken)
            .ConfigureAwait(false);
        ServerBranding? branding = await GetJsonAsync<ServerBranding>(root + "/api/v2/theme/branding", cancellationToken)
            .ConfigureAwait(false);

        string name = string.IsNullOrWhiteSpace(branding?.ServerName) ? baseUri.Host : branding.ServerName;
        string id = string.IsNullOrWhiteSpace(serverIdentity?.ServerId) ? baseUri.GetLeftPart(UriPartial.Authority) : serverIdentity.ServerId;
        return new ServerConnection(new Uri(root + "/"), id, name, setup.NeedsSetup, info.ServerVersion);
    }

    private async Task<HttpResponseMessage> GetAsync(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("User-Agent", identity.UserAgent);
        foreach (KeyValuePair<string, string> header in identity.ServerHeaders())
        {
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        try
        {
            return await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new ServerConnectException(ServerConnectFailure.Unreachable, $"Couldn't reach the server: {ex.Message}");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ServerConnectException(ServerConnectFailure.Unreachable, "The server didn't answer in time.");
        }
    }

    private async Task<T?> GetJsonAsync<T>(string url, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            using HttpResponseMessage response = await GetAsync(url, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<T>(SiloJson.Options, cancellationToken).ConfigureAwait(false)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (ServerConnectException)
        {
            return null;
        }
    }
}
