using System.Net.Http.Headers;
using Veyra.Core.Http;

namespace Veyra.Core.Playback;

/// <summary>Raw calls of Silo's playback protocol v3 (<c>/api/v2/playback</c>, <c>/api/v2/watch</c>).</summary>
public sealed class PlaybackApi(SiloClient client)
{
    private PlaybackCapabilities? _capabilities;

    public SiloClient Client { get; } = client;

    public async Task<PlaybackCapabilities> GetCapabilitiesAsync(bool refresh = false, CancellationToken cancellationToken = default)
    {
        if (_capabilities is { } cached && !refresh)
        {
            return cached;
        }

        _capabilities = await Client.GetAsync<PlaybackCapabilities>("/api/v2/playback/capabilities", AuthMode.Profile, cancellationToken)
            .ConfigureAwait(false);
        return _capabilities;
    }

    public Task<WatchDetail> GetWatchAsync(string contentId, string? fileId = null, CancellationToken cancellationToken = default) =>
        Client.GetAsync<WatchDetail>(new Query().Add("file_id", fileId).Apply($"/api/v2/watch/{Uri.EscapeDataString(contentId)}"),
            AuthMode.Profile, cancellationToken);

    public Task<PlaybackDecision> StartAsync(object body, CancellationToken cancellationToken = default) =>
        Client.SendAsync<PlaybackDecision>(HttpMethod.Post, "/api/v2/playback/start", body, AuthMode.Profile, singleAttempt: false,
            cancellationToken);

    public Task<PlaybackDecision> ReplanAsync(string sessionId, object body, CancellationToken cancellationToken = default) =>
        Client.SendAsync<PlaybackDecision>(HttpMethod.Post, $"/api/v2/playback/{Uri.EscapeDataString(sessionId)}/replan", body,
            AuthMode.Profile, singleAttempt: false, cancellationToken);

    public Task<PlaybackMutation> ReportProgressAsync(string sessionId, string installationId, long sequence, double position, bool paused,
        CancellationToken cancellationToken = default) =>
        Client.SendAsync<PlaybackMutation>(HttpMethod.Post, $"/api/v2/playback/{Uri.EscapeDataString(sessionId)}/progress",
            new { installation_id = installationId, sequence, position = Math.Max(0, position), is_paused = paused },
            AuthMode.Profile, singleAttempt: false, cancellationToken);

    /// <summary>Ends a session. <paramref name="stopId"/> stays the same on every retry of one stop.</summary>
    public Task<PlaybackMutation> StopAsync(string sessionId, string installationId, Guid stopId, long? sequence, double? position, bool? paused,
        CancellationToken cancellationToken = default) =>
        Client.SendAsync<PlaybackMutation>(HttpMethod.Delete, $"/api/v2/playback/{Uri.EscapeDataString(sessionId)}",
            new
            {
                installation_id = installationId,
                stop_id = stopId.ToString(),
                sequence,
                position = position is { } p ? Math.Max(0, p) : (double?)null,
                is_paused = paused,
            },
            AuthMode.Profile, singleAttempt: false, cancellationToken);

    public Task<WatchTrickplay> GetTrickplayAsync(string contentId, string fileId, CancellationToken cancellationToken = default) =>
        Client.GetAsync<WatchTrickplay>(
            new Query().Add("file_id", fileId).Apply($"/api/v2/watch/{Uri.EscapeDataString(contentId)}/trickplay"),
            AuthMode.Profile, cancellationToken);

    /// <summary>
    /// Downloads a subtitle sidecar or font bundle. These URLs carry no stream token, so the app fetches
    /// them with its own credentials and gives mpv a local file.
    /// </summary>
    public async Task<byte[]> DownloadAuthorizedAsync(string serverUrl, CancellationToken cancellationToken = default)
    {
        Uri uri = Client.ResolveUrl(serverUrl) ?? throw new ArgumentException("Empty URL.", nameof(serverUrl));
        if (!Client.IsTrustedOrigin(uri))
        {
            using var http = new HttpClient();
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(ClientIdentity.ProductName, Client.Identity.Version));
            return await http.GetByteArrayAsync(uri, cancellationToken).ConfigureAwait(false);
        }

        string path = uri.PathAndQuery;
        string basePath = Client.BaseUri.AbsolutePath.TrimEnd('/');
        if (basePath.Length > 0 && path.StartsWith(basePath, StringComparison.Ordinal))
        {
            path = path[basePath.Length..];
        }

        using HttpResponseMessage response = await Client.SendRawAsync(HttpMethod.Get, path, null, AuthMode.Profile, singleAttempt: false,
            cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }
}
