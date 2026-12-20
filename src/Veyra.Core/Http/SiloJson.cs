using System.Text.Json;
using System.Text.Json.Serialization;

namespace Veyra.Core.Http;

/// <summary>JSON conventions of the Silo v2 wire: snake_case, lenient decoding, omit nulls on write.</summary>
public static class SiloJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DictionaryKeyPolicy = null,
            // Optional request members must be omitted rather than sent as null (the server 422s on explicit null).
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
