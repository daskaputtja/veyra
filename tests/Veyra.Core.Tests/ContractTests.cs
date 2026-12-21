using System.Reflection;
using System.Text.Json;
using Veyra.Core.Http;
using Veyra.Core.Models;
using Veyra.Core.Playback;
using Xunit;

namespace Veyra.Core.Tests;

/// <summary>
/// Checks every Veyra wire model against Silo's OpenAPI contract: each property must exist in the
/// schema and have a compatible JSON type. A mismatch here is a page that fails to load in the app.
/// </summary>
public sealed class ContractTests
{
    public static TheoryData<string, string> Models() => new()
    {
        { nameof(CatalogItem), "CatalogItem" },
        { nameof(CatalogItemOverlay), "CatalogItemOverlay" },
        { nameof(CatalogItemUserState), "CatalogItemUserState" },
        { nameof(Section), "Section" },
        { nameof(SectionCollectionCard), "SectionCollectionCard" },
        { nameof(CatalogBrowsePage), "CatalogBrowseCollection" },
        { nameof(PageInfo), "PageInfo" },
        { nameof(UserLibrary), "UserLibrary" },
        { nameof(CatalogItemDetail), "CatalogItemDetail" },
        { nameof(CatalogRating), "CatalogRating" },
        { nameof(CastCredit), "CastCredit" },
        { nameof(CrewCredit), "CrewCredit" },
        { nameof(FileVersion), "FileVersion" },
        { nameof(VideoTrack), "VideoTrack" },
        { nameof(AudioTrack), "AudioTrack" },
        { nameof(VersionSubtitleTrack), "VersionSubtitleTrack" },
        { nameof(Marker), "Marker" },
        { nameof(VersionChapter), "VersionChapter" },
        { nameof(WatchRollup), "WatchRollup" },
        { nameof(Season), "Season" },
        { nameof(Episode), "Episode" },
        { nameof(EpisodeFile), "EpisodeFile" },
        { nameof(Person), "Person" },
        { nameof(Profile), "Profile" },
        { nameof(Account), "Account" },
        { nameof(WatchDetail), "WatchDetail" },
        { nameof(WatchFileVersion), "WatchFileVersion" },
        { nameof(WatchAudioTrack), "WatchAudioTrack" },
        { nameof(WatchSubtitleTrack), "WatchSubtitleTrack" },
        { nameof(WatchUserData), "WatchUserData" },
        { nameof(PlaybackPlan), "PlaybackPlan" },
        { nameof(PlaybackSource), "PlaybackSource" },
        { nameof(TimelineV3), "TimelineV3" },
        { nameof(SubtitleInventoryItemV3), "SubtitleInventoryItemV3" },
        { nameof(WatchTrickplay), "WatchTrickplay" },
        { nameof(PlaybackCapabilities), "PlaybackCapabilities" },
        { nameof(RecommendationRow), "RecommendationRow" },
        { nameof(RecommendationRowCollection), "RecommendationRowCollection" },
        { nameof(LibraryCollectionCard), "LibraryCollectionCard" },
        { nameof(LibraryCollectionGroup), "LibraryCollectionGroup" },
        { nameof(LibraryCollectionUngrouped), "LibraryCollectionUngrouped" },
        { nameof(LibraryCollectionTab), "LibraryCollectionTab" },
        { nameof(CatalogItemList), "FavoriteCollection" },
        { nameof(PersonalCollection), "PersonalCollection" },
        { nameof(PersonalCollectionCollection), "PersonalCollectionCollection" },
        { nameof(CalendarEvent), "CalendarEvent" },
        { nameof(CalendarDay), "CalendarDay" },
        { nameof(Calendar), "Calendar" },
        { nameof(NotificationItem), "NotificationItem" },
        { nameof(NotificationListOutputBody), "NotificationListOutputBody" },
        { nameof(NotificationCountOutputBody), "NotificationCountOutputBody" },
        { nameof(FeatureStatus), "FeatureStatus" },
        { nameof(RequestMediaState), "RequestMediaState" },
        { nameof(RequestMediaResult), "RequestMediaResult" },
        { nameof(RequestMediaPage), "RequestMediaPage" },
        { nameof(DiscoverSection), "DiscoverSection" },
        { nameof(DiscoverSectionCollection), "DiscoverSectionCollection" },
        { nameof(MediaRequest), "MediaRequest" },
        { nameof(MediaRequestCollection), "MediaRequestCollection" },
        { nameof(HistoryCard), "HistoryCard" },
        { nameof(HistoryWatch), "HistoryWatch" },
        { nameof(HistoryCollection), "HistoryCollection" },
        { nameof(Veyra.Core.Realtime.EventsSocketTicket), "EventsSocketTicket" },
    };

    [Theory]
    [MemberData(nameof(Models))]
    public void ModelMatchesSiloSchema(string model, string schema)
    {
        using JsonDocument? doc = LoadOpenApi();
        if (doc is null)
        {
            Assert.NotEqual("1", Environment.GetEnvironmentVariable("VEYRA_REQUIRE_CONFORMANCE"));
            return;
        }

        Type type = typeof(SiloClient).Assembly.GetTypes().Single(t => t.Name == model);
        JsonElement props = doc.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(schema).GetProperty("properties");
        var problems = new List<string>();
        foreach (PropertyInfo p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanWrite && type.GetConstructors().All(c => c.GetParameters().All(a => !string.Equals(a.Name, p.Name, StringComparison.OrdinalIgnoreCase))))
            {
                continue; // computed, not on the wire
            }

            string wire = JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name);
            if (!props.TryGetProperty(wire, out JsonElement spec))
            {
                problems.Add($"{wire}: not in schema");
                continue;
            }

            string? mismatch = Compatible(p.PropertyType, spec, doc.RootElement);
            if (mismatch is not null)
            {
                problems.Add($"{wire}: {mismatch}");
            }
        }

        Assert.True(problems.Count == 0, $"{model} vs {schema}: " + string.Join("; ", problems));
    }

    private static string? Compatible(Type clr, JsonElement spec, JsonElement root)
    {
        Type t = Nullable.GetUnderlyingType(clr) ?? clr;
        if (spec.TryGetProperty("$ref", out _) || spec.TryGetProperty("anyOf", out _) || spec.TryGetProperty("oneOf", out _))
        {
            return t.IsClass && t != typeof(string) ? null : $"schema is an object, model is {t.Name}";
        }

        string jsonType = spec.TryGetProperty("type", out JsonElement ty)
            ? ty.ValueKind == JsonValueKind.Array ? ty.EnumerateArray().First(x => x.GetString() != "null").GetString()! : ty.GetString()!
            : "object";
        string? format = spec.TryGetProperty("format", out JsonElement f) ? f.GetString() : null;
        bool ok = jsonType switch
        {
            "string" when format is "date-time" => t == typeof(DateTimeOffset) || t == typeof(string),
            "string" => t == typeof(string),
            "integer" => t == typeof(int) || t == typeof(long),
            "number" => t == typeof(double) || t == typeof(decimal),
            "boolean" => t == typeof(bool),
            "array" => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IReadOnlyList<>),
            "object" => t.IsClass || (t.IsGenericType && t.Name.StartsWith("IReadOnlyDictionary", StringComparison.Ordinal)),
            _ => true,
        };
        return ok ? null : $"schema {jsonType}{(format is null ? string.Empty : "/" + format)}, model {t.Name}";
    }

    private static JsonDocument? LoadOpenApi()
    {
        foreach (string root in new[] { Environment.GetEnvironmentVariable("SILO_SERVER_DIR") ?? string.Empty, Path.Combine(AppContext.BaseDirectory, "../../../../../../silo-server") })
        {
            string path = Path.Combine(root, "contracts/api/v2/openapi.json");
            if (root.Length > 0 && File.Exists(path))
            {
                return JsonDocument.Parse(File.ReadAllText(path));
            }
        }

        return null;
    }
}

public sealed class NullTolerance
{
    [Fact]
    public void NullListsFromTheServerBecomeEmpty()
    {
        const string json = """{"content_id":"m","type":"movie","title":"T","genres":null,"cast":null,"crew":null,"ratings":null,"versions":null}""";
        CatalogItemDetail detail = System.Text.Json.JsonSerializer.Deserialize<CatalogItemDetail>(json, Veyra.Core.Http.SiloJson.Options)!;
        Assert.Empty(detail.Genres);
        Assert.Empty(detail.Cast);
        Assert.Empty(detail.Versions);
        Section section = System.Text.Json.JsonSerializer.Deserialize<Section>("""{"id":"s","section_type":"x","title":"X","items":null}""", Veyra.Core.Http.SiloJson.Options)!;
        Assert.False(section.HasContent);
    }
}
