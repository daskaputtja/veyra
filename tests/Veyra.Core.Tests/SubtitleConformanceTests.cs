using System.Text.Json;
using Veyra.Core.Playback;
using Xunit;

namespace Veyra.Core.Tests;

/// <summary>
/// Runs Silo's own cross-client subtitle conformance cases. The contract file lives in the
/// silo-server repository; point SILO_SERVER_DIR at a checkout (CI does a sparse checkout).
/// </summary>
public sealed class SubtitleConformanceTests
{
    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        if (Load() is { } doc)
        {
            foreach (JsonElement c in doc.RootElement.GetProperty("cases").EnumerateArray())
            {
                data.Add(c.GetProperty("name").GetString()!);
            }
        }
        else
        {
            data.Add("<conformance file not found>");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void MatchesSiloConformanceCase(string name)
    {
        using JsonDocument? doc = Load();
        if (doc is null)
        {
            Assert.NotEqual("1", Environment.GetEnvironmentVariable("VEYRA_REQUIRE_CONFORMANCE"));
            return;
        }

        JsonElement c = doc.RootElement.GetProperty("cases").EnumerateArray().Single(x => x.GetProperty("name").GetString() == name);
        var tracks = c.GetProperty("tracks").EnumerateArray().Select(t => new SubtitleCandidate(
            t.GetProperty("index").GetInt32(),
            Str(t, "language"),
            Str(t, "codec"),
            Str(t, "source"),
            Str(t, "title"),
            Bool(t, "forced"),
            Bool(t, "hearing_impaired"),
            Bool(t, "burn_in"),
            Bool(t, "unplayable"))).ToList();

        SubtitleTrackSignature? signature = null;
        if (c.TryGetProperty("track_signature", out JsonElement s) && s.ValueKind == JsonValueKind.Object)
        {
            signature = new SubtitleTrackSignature(Str(s, "source"), Str(s, "language"), Str(s, "codec"), Str(s, "label"),
                Bool(s, "forced"), Bool(s, "hearing_impaired"));
        }

        int? expected = c.GetProperty("expected_index").ValueKind == JsonValueKind.Null
            ? null
            : c.GetProperty("expected_index").GetInt32();

        int? actual = SubtitleResolver.Resolve(
            Str(c, "mode"),
            tracks,
            c.TryGetProperty("preferred_language", out JsonElement p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null,
            Str(c, "audio_language"),
            Bool(c, "show_forced"),
            signature);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("eng", "en")]
    [InlineData("fre", "fr")]
    [InlineData("pt_br", "pt-BR")]
    [InlineData("zh-hant", "zh-Hant")]
    [InlineData("English", "en")]
    [InlineData("", null)]
    [InlineData("x", null)]
    public void CanonicalisesLanguageTags(string input, string? expected) =>
        Assert.Equal(expected, LanguageTags.Canonical(input));

    private static JsonDocument? Load()
    {
        string[] roots =
        [
            Environment.GetEnvironmentVariable("SILO_SERVER_DIR") ?? string.Empty,
            "/home/user/silo-server/silo-server",
            Path.Combine(AppContext.BaseDirectory, "../../../../../../silo-server"),
        ];
        foreach (string root in roots.Where(r => r.Length > 0))
        {
            string path = Path.Combine(root, "contracts/playback/subtitle-selection-conformance.json");
            if (File.Exists(path))
            {
                return JsonDocument.Parse(File.ReadAllText(path));
            }
        }

        return null;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;
}
