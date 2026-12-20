using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Veyra.Core.Http;
using Veyra.Core.Playback;

namespace Veyra.Core.WatchParty;

/// <summary>Whether this server can host a Watch Party for this client, and why not.</summary>
public sealed record WatchPartyAvailability(bool Available, string? Reason, WatchTogetherCapabilities? Rooms, PlaybackCapabilities? Playback)
{
    public bool HasSourceFallback => Playback?.Has("watch_party_source_fallback_v1") == true;
}

/// <summary>HTTP calls of Silo's Watch Together rooms (<c>/api/v2/watch-together</c>).</summary>
public sealed class WatchPartyApi(SiloClient client, PlaybackApi playback)
{
    private const string Base = "/api/v2/watch-together";

    public SiloClient Client { get; } = client;

    /// <summary>The same rule as Silo's apps: rooms and the playback coordinator must both be available and allowed.</summary>
    public async Task<WatchPartyAvailability> GetAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        WatchTogetherCapabilities rooms = await Client.GetAsync<WatchTogetherCapabilities>($"{Base}/capabilities", AuthMode.Profile, cancellationToken)
            .ConfigureAwait(false);
        PlaybackCapabilities pb = await playback.GetCapabilitiesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var missing = new List<string>();
        if (rooms.State != "available")
        {
            missing.Add("rooms");
        }

        if (rooms.SocketProtocol != "silo.room.v2")
        {
            missing.Add("room socket");
        }

        if (!rooms.ConnectionReplaced)
        {
            missing.Add("connection replacement");
        }

        if (pb.State != "available" || !pb.Has("watch_party_coordinator_v1") || !pb.Has("fixed_media_file_v1"))
        {
            missing.Add("synchronised playback");
        }

        if (missing.Count > 0)
        {
            return new WatchPartyAvailability(false, "This Silo server doesn't support Watch Party (missing: " + string.Join(", ", missing) + ").", rooms, pb);
        }

        return rooms.Allowed && pb.Allowed
            ? new WatchPartyAvailability(true, null, rooms, pb)
            : new WatchPartyAvailability(false, "Watch Party isn't allowed for this profile.", rooms, pb);
    }

    public Task<RoomRead> CreateAsync(string selectionMode = "host_pick", CancellationToken cancellationToken = default) =>
        Client.SendAsync<RoomRead>(HttpMethod.Post, $"{Base}/rooms", new { room_id = Guid.NewGuid().ToString(), selection_mode = selectionMode },
            AuthMode.Profile, singleAttempt: false, cancellationToken);

    /// <summary>Joins with an 8-character code or an invite token.</summary>
    public Task<RoomRead> JoinAsync(string? code, string? joinToken, CancellationToken cancellationToken = default) =>
        Client.SendAsync<RoomRead>(HttpMethod.Post, $"{Base}/join",
            string.IsNullOrEmpty(joinToken) ? new { code = NormalizeCode(code ?? string.Empty) } : (object)new { join_token = joinToken },
            AuthMode.Profile, singleAttempt: true, cancellationToken);

    public Task<RoomRead> ReadAsync(string roomId, string proof, CancellationToken cancellationToken = default) =>
        WithProof<RoomRead>(HttpMethod.Get, $"{Base}/rooms/{Esc(roomId)}", proof, null, cancellationToken);

    public Task EndAsync(string roomId, CancellationToken cancellationToken = default) =>
        Client.SendAsync(HttpMethod.Delete, $"{Base}/rooms/{Esc(roomId)}", null, AuthMode.Profile, singleAttempt: true, cancellationToken);

    /// <summary>Stage a title in a Host Picks lobby (nothing plays yet).</summary>
    public Task<RoomRead> StageAsync(string roomId, string contentId, string? fileId, string? libraryId, CancellationToken cancellationToken = default) =>
        Client.SendAsync<RoomRead>(HttpMethod.Put, $"{Base}/rooms/{Esc(roomId)}/staged-selection",
            new { content_id = contentId, file_id = fileId, library_id = libraryId }, AuthMode.Profile, singleAttempt: false, cancellationToken);

    /// <summary>Starts the staged title for everyone. Not retried: on doubt, re-read the room.</summary>
    public Task<RoomRead> StartAsync(string roomId, CancellationToken cancellationToken = default) =>
        Client.SendAsync<RoomRead>(HttpMethod.Post, $"{Base}/rooms/{Esc(roomId)}/playback/start", null, AuthMode.Profile, singleAttempt: true,
            cancellationToken);

    /// <summary>Selects and starts a title in one step ("Play in room").</summary>
    public Task<RoomRead> SelectAsync(string roomId, string contentId, string? fileId, string? libraryId, CancellationToken cancellationToken = default) =>
        Client.SendAsync<RoomRead>(HttpMethod.Put, $"{Base}/rooms/{Esc(roomId)}/selection",
            new { content_id = contentId, file_id = fileId, library_id = libraryId }, AuthMode.Profile, singleAttempt: true, cancellationToken);

    /// <summary>Returns everyone to the lobby, keeping the title staged.</summary>
    public Task<RoomRead> StopAsync(string roomId, CancellationToken cancellationToken = default) =>
        Client.SendAsync<RoomRead>(HttpMethod.Post, $"{Base}/rooms/{Esc(roomId)}/playback/stop", null, AuthMode.Profile, singleAttempt: false,
            cancellationToken);

    /// <summary>"Host only" or "Everyone" (guests may play, pause and seek).</summary>
    public Task<RoomRead> SetPolicyAsync(string roomId, bool everyone, CancellationToken cancellationToken = default) =>
        Client.SendAsync<RoomRead>(new HttpMethod("PATCH"), $"{Base}/rooms/{Esc(roomId)}/policy",
            new { guest_control_policy = everyone ? "guest_play_pause" : "host_only", guests_can_seek = everyone },
            AuthMode.Profile, singleAttempt: false, cancellationToken);

    public Task<RoomSocketTicket> MintTicketAsync(string roomId, string proof, CancellationToken cancellationToken = default) =>
        WithProof<RoomSocketTicket>(HttpMethod.Post, $"{Base}/rooms/{Esc(roomId)}/ws-ticket", proof, null, cancellationToken);

    public Task<RoomRead> SourceFallbackAsync(string roomId, string proof, long selectionRevision, string failedFileId, string reason,
        CancellationToken cancellationToken = default) =>
        WithProof<RoomRead>(HttpMethod.Post, $"{Base}/rooms/{Esc(roomId)}/source-fallback", proof,
            new { selection_revision = selectionRevision, failed_file_id = failedFileId, reason }, cancellationToken);

    /// <summary>The room socket URL (ws:// for http servers).</summary>
    public Uri SocketUri(string roomId)
    {
        var b = new UriBuilder(Client.BuildUri($"{Base}/rooms/{Esc(roomId)}/ws"));
        b.Scheme = b.Scheme == Uri.UriSchemeHttps ? "wss" : "ws";
        return b.Uri;
    }

    /// <summary>Removes spaces and dashes and upper-cases; null if it can't be a room code.</summary>
    public static string? NormalizeCode(string input)
    {
        string code = new string((input ?? string.Empty).Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray()).ToUpperInvariant();
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return code.Length == 8 && code.All(alphabet.Contains) ? code : null;
    }

    /// <summary>Reads a join token from a pasted web link (…/rooms/join?token=…) or silo://watch-party link.</summary>
    public static string? JoinTokenFromLink(string input)
    {
        if (!Uri.TryCreate((input ?? string.Empty).Trim(), UriKind.Absolute, out Uri? uri))
        {
            return null;
        }

        bool web = (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && uri.AbsolutePath.EndsWith("/rooms/join", StringComparison.Ordinal);
        bool app = uri.Scheme == "silo" && uri.Host == "watch-party";
        if (!web && !app)
        {
            return null;
        }

        foreach (string part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0] == "token" && kv[1].Length > 0)
            {
                return Uri.UnescapeDataString(kv[1]);
            }
        }

        return null;
    }

    private async Task<T> WithProof<T>(HttpMethod method, string path, string proof, object? body, CancellationToken cancellationToken)
    {
        // The room proof rides in X-Room-Token alongside normal profile auth.
        using HttpResponseMessage response = await Client.SendRawAsync(method, path, body, AuthMode.Profile, singleAttempt: false,
            new Dictionary<string, string> { ["X-Room-Token"] = proof }, cancellationToken).ConfigureAwait(false);
        T? value = await JsonSerializer.DeserializeAsync<T>(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
            SiloJson.Options, cancellationToken).ConfigureAwait(false);
        return value ?? throw new SiloApiException("invalid_response", "Empty room answer.");
    }

    private static string Esc(string id) => Uri.EscapeDataString(id);
}
