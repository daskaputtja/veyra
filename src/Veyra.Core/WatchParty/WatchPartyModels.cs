using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Veyra.Core.WatchParty;

/// <summary>Reads an id the server sends as a JSON string (HTTP) or number (room socket).</summary>
public sealed class FlexibleIdConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.String => reader.GetString(),
        JsonTokenType.Number => reader.TryGetInt64(out long n) ? n.ToString(CultureInfo.InvariantCulture) : reader.GetDouble().ToString(CultureInfo.InvariantCulture),
        JsonTokenType.Null => null,
        _ => throw new JsonException($"Expected an id, got {reader.TokenType}."),
    };

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (value is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteStringValue(value);
        }
    }
}

/// <summary><c>GET /api/v2/watch-together/capabilities</c>.</summary>
public sealed record WatchTogetherCapabilities(
    string State,
    bool Allowed,
    string Revision,
    bool StagedSelection,
    bool StopPlayback,
    bool SelectionModeSwitch,
    bool LobbyReady,
    bool Picker,
    bool MemberState,
    bool VoteHostOverride,
    bool ConnectionReplaced,
    bool PartyUpgrades,
    int MaxMemberStateIds,
    string SocketProtocol);

public sealed record RoomMember
{
    [JsonConverter(typeof(FlexibleIdConverter))]
    public string? UserId { get; init; }

    public string? ProfileId { get; init; }

    public string DisplayName { get; init; } = string.Empty;

    public bool IsHost { get; init; }

    public bool IsSelf { get; init; }

    public bool Connected { get; init; }

    public bool LobbyReady { get; init; }

    public bool? IsReady { get; init; }

    public bool? IsBuffering { get; init; }

    public bool? IsSyncing { get; init; }
}

public sealed record UpNext(string TransitionId, DateTimeOffset StartsAt, int ReadyCount, int ParticipantCount);

/// <summary>The room as one member sees it (<c>WatchTogetherRoomSnapshot</c>).</summary>
public sealed record RoomSnapshot
{
    public required string RoomId { get; init; }

    /// <summary><c>lobby</c>, <c>playing</c> or <c>ended</c>.</summary>
    public required string Phase { get; init; }

    /// <summary><c>idle</c>, <c>waiting</c>, <c>paused</c> or <c>playing</c>.</summary>
    public string PlaybackState { get; init; } = "idle";

    public string SelectionMode { get; init; } = "host_pick";

    public long SelectionRevision { get; init; }

    public string? SelectedContentId { get; init; }

    [JsonConverter(typeof(FlexibleIdConverter))]
    public string? SelectedFileId { get; init; }

    [JsonConverter(typeof(FlexibleIdConverter))]
    public string? SelectedLibraryId { get; init; }

    public string Code { get; init; } = string.Empty;

    public string GuestControlPolicy { get; init; } = "host_only";

    public bool IsPaused { get; init; }

    public double AnchorPositionSeconds { get; init; }

    public DateTimeOffset? AnchorUpdatedAt { get; init; }

    public long Generation { get; init; }

    public int MemberCount { get; init; }

    public bool HostConnected { get; init; }

    public string SelfRole { get; init; } = "guest";

    public bool SelfCanControlTransport { get; init; }

    public bool SelfCanManageRoom { get; init; }

    public bool? SelfCanSeek { get; init; }

    public bool GuestsCanSeek { get; init; }

    public bool? AutoAdvance { get; init; }

    public bool? SelfIgnoreWait { get; init; }

    public string? AttachedSessionId { get; init; }

    public string? InvitePath { get; init; }

    public double? ResumePositionSeconds { get; init; }

    public UpNext? UpNext { get; init; }

    public bool? PreparationPending { get; init; }

    public IReadOnlyList<RoomMember> Members { get; init => field = value ?? []; } = [];

    public bool IsHost => SelfRole == "host";

    public bool IsLobby => Phase == "lobby";

    public bool IsPlaying => Phase == "playing";

    public bool IsEnded => Phase == "ended";

    /// <summary>Seek allowed (servers without the field: host who controls transport).</summary>
    public bool CanSeek => SelfCanSeek ?? (IsHost && SelfCanControlTransport);

    public RoomMember? Self => Members.FirstOrDefault(m => m.IsSelf);
}

/// <summary>Every successful room call answers the room and a fresh room proof.</summary>
public sealed record RoomRead(RoomSnapshot Room, string RoomAccessToken);

/// <summary>A scheduled play/pause/seek the server sends to everyone (or one member).</summary>
public sealed record TransportCommand
{
    public required string CommandId { get; init; }

    public string? SessionId { get; init; }

    public long SelectionRevision { get; init; }

    /// <summary><c>play</c>, <c>pause</c> or <c>seek</c>.</summary>
    public required string Action { get; init; }

    public double PositionSeconds { get; init; }

    public DateTimeOffset ExecuteAt { get; init; }

    public DateTimeOffset IssuedAt { get; init; }

    /// <summary>Room playback state after the command (<c>waiting</c> = readiness barrier).</summary>
    public string PlaybackState { get; init; } = "playing";

    /// <summary>Whether the room clock runs after this command.</summary>
    public bool RoomPlays => Action != "pause" && PlaybackState == "playing";

    /// <summary>Room position at <paramref name="serverNow"/>.</summary>
    public double PositionAt(DateTimeOffset serverNow) =>
        PositionSeconds + (RoomPlays ? Math.Max(0, (serverNow - ExecuteAt).TotalSeconds) : 0);
}

public sealed record RoomActivity(string? EventId, string? ActorName, string Action, double? PositionSeconds)
{
    public string Text => Action switch
    {
        "joined" => $"{ActorName} joined",
        "left" => $"{ActorName} left",
        "play" => $"{ActorName} pressed play",
        "pause" => $"{ActorName} paused",
        "seek" => $"{ActorName} jumped to {Clock(PositionSeconds)}",
        "skip_intro" => $"{ActorName} skipped the intro",
        "skip_recap" => $"{ActorName} skipped the recap",
        _ => $"{ActorName}: {Action}",
    };

    private static string Clock(double? s) =>
        s is { } v ? TimeSpan.FromSeconds(Math.Max(0, v)).ToString(v >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture) : string.Empty;
}

public sealed record RoomSocketTicket(string Ticket, int ExpiresIn, int MaxConnectionSeconds, string Protocol);
