using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SurabilityLauncher.Core.Util;

public static class JsonUtil
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Snake-case reader for Thunderstore/GitHub payloads.</summary>
    public static readonly JsonSerializerOptions SnakeOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    /// <summary>
    /// Escapes raw control characters that appear inside JSON string literals.
    /// Thunderstore changelogs/READMEs sometimes contain them, which strict parsers reject.
    /// </summary>
    public static string SanitizeControlChars(string json)
    {
        StringBuilder? sb = null;
        var inString = false;
        var escaped = false;
        for (var i = 0; i < json.Length; i++)
        {
            var c = json[i];
            if (inString)
            {
                if (escaped) { escaped = false; }
                else if (c == '\\') { escaped = true; }
                else if (c == '"') { inString = false; }
                else if (c < 0x20)
                {
                    sb ??= new StringBuilder(json, 0, i, json.Length + 16);
                    sb.Append(c switch
                    {
                        '\n' => "\\n",
                        '\r' => "\\r",
                        '\t' => "\\t",
                        _ => $"\\u{(int)c:x4}",
                    });
                    continue;
                }
            }
            else if (c == '"')
            {
                inString = true;
            }
            sb?.Append(c);
        }
        return sb?.ToString() ?? json;
    }

    public static T? DeserializeTolerant<T>(string json, JsonSerializerOptions? options = null)
    {
        // Strip a UTF-8 BOM if one survived decoding.
        if (json.Length > 0 && json[0] == '\uFEFF') json = json[1..];
        return JsonSerializer.Deserialize<T>(SanitizeControlChars(json), options ?? SnakeOptions);
    }
}
