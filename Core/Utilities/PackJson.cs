using System.Text.Json;
using System.Text.Json.Nodes;

namespace NexoConverter.Core;

/// <summary>
/// Reads resource-pack JSON the way Minecraft (Gson) does: comments and trailing commas are allowed and a key
/// that appears twice in one object keeps its last value. <see cref="JsonNode.Parse(string, JsonNodeOptions?, JsonDocumentOptions)"/>
/// accepts duplicate keys at parse time but throws later, on first access to the object, which escaped the
/// try/catch around the parse and aborted a whole conversion (e.g. a vanilla enchanting_table.json with two
/// "gui_light" keys). The tree returned here is fully built, so it never throws later.
/// </summary>
public static class PackJson
{
    public static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>Parses <paramref name="text"/>; throws <see cref="JsonException"/> only for invalid JSON.</summary>
    public static JsonNode? Parse(string text, JsonDocumentOptions? options = null)
    {
        using var doc = JsonDocument.Parse(text, options ?? Options);
        return Build(doc.RootElement);
    }

    /// <summary>The first complete value of a file with leftover text after it (a pasted list, a second object).</summary>
    public static JsonNode? ParseFirstValue(string text)
    {
        var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(text),
            new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        using var doc = JsonDocument.ParseValue(ref reader);
        return Build(doc.RootElement);
    }

    private static JsonNode? Build(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                var o = new JsonObject();
                foreach (var p in e.EnumerateObject()) o[p.Name] = Build(p.Value);   // indexer: last value wins
                return o;
            case JsonValueKind.Array:
                var a = new JsonArray();
                foreach (var it in e.EnumerateArray()) a.Add(Build(it));
                return a;
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return null;
            default:
                return JsonValue.Create(e.Clone());
        }
    }
}
