using System.Text.Json;

namespace EsCode.Infrastructure.Llm;

/// <summary>
/// Reads the models of <c>GET /api/service/models</c> (or <c>POST /api/service/models</c>). Accepted shapes:
/// an array, or an object holding the array under <c>models</c>, <c>data</c>, <c>items</c>, <c>result</c> or
/// <c>chatModels</c>; each item a string or an object with <c>modelKey</c>, <c>key</c>, <c>id</c> or <c>name</c>.
/// Duplicates, inactive models, embedding models and image-generation pseudo-models are dropped.
/// </summary>
internal static class LcwGptModelList
{
    private static readonly string[] ArrayProperties = ["models", "data", "items", "result", "chatModels"];
    private static readonly string[] IdProperties = ["modelKey", "key", "id", "name"];
    private static readonly string[] DisplayProperties = ["displayName", "title", "name"];

    /// <exception cref="JsonException">The body is not JSON.</exception>
    public static List<string> Parse(string body) =>
        ParseModels(body, string.Empty).Select(m => m.Id).ToList();

    /// <exception cref="JsonException">The body is not JSON.</exception>
    public static List<Domain.Entities.LlmModelInfo> ParseModels(string body, string providerId)
    {
        var root = JsonElement.Parse(body);
        var models = new List<Domain.Entities.LlmModelInfo>();
        if (FindArray(root) is not { } array) return models;

        foreach (var item in array.EnumerateArray())
        {
            if (!IsUsableChatModel(item)) continue;
            var id = ReadId(item)?.Trim();
            if (string.IsNullOrEmpty(id) ||
                IsNonChatModelId(id) ||
                models.Any(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var model = new Domain.Entities.LlmModelInfo
            {
                Id = id,
                DisplayName = ReadDisplayName(item) ?? id,
                ProviderId = providerId,
                ContextWindow = Application.Services.Models.KnownModelLimits.DefaultContextWindow,
                MaxOutputTokens = Application.Services.Models.KnownModelLimits.DefaultMaxOutputTokens,
                SupportsTools = true,
                SupportsStreaming = true
            };

            if (item.ValueKind == JsonValueKind.Object)
            {
                if (item.TryGetProperty("supportsVision", out var sv) && sv.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    model.SupportsVision = sv.GetBoolean();
                }
                if (ReadDecimal(item, "inputTokenPrice") is > 0 and var inPrice)
                {
                    model.InputPricePerMTok = inPrice;
                }
                if (ReadDecimal(item, "outputTokenPrice") is > 0 and var outPrice)
                {
                    model.OutputPricePerMTok = outPrice;
                }
                if (ReadInt(item, "maxChatLength") is > 0 and var maxChat)
                {
                    model.ContextWindow = maxChat;
                }
                if (ReadInt(item, "maxMessageOutputTokens") is > 0 and var maxOut)
                {
                    model.MaxOutputTokens = maxOut;
                }
            }

            Application.Services.Models.KnownModelLimits.ApplyTo(model);
            models.Add(model);
        }
        return models;
    }

    private static bool IsUsableChatModel(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return true;
        if (item.TryGetProperty("isActive", out var active) && active.ValueKind == JsonValueKind.False)
        {
            return false;
        }
        if (item.TryGetProperty("isDeprecated", out var deprecated) && deprecated.ValueKind == JsonValueKind.True)
        {
            return false;
        }
        if (item.TryGetProperty("category", out var category) && category.ValueKind == JsonValueKind.String)
        {
            var cat = category.GetString();
            if (string.Equals(cat, "embedding", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cat, "image-generation", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsNonChatModelId(string id) =>
        id.Contains("embed", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(id, "image-generation", StringComparison.OrdinalIgnoreCase);

    private static JsonElement? FindArray(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array) return root;
        if (root.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in ArrayProperties)
        {
            if (root.TryGetProperty(name, out var value))
            {
                if (value.ValueKind == JsonValueKind.Array) return value;
                if (value.ValueKind == JsonValueKind.Object && FindArray(value) is { } nested) return nested;
            }
        }
        return null;
    }

    private static string? ReadId(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.String) return item.GetString();
        if (item.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in IdProperties)
        {
            if (item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString();
            }
        }
        return null;
    }

    private static string? ReadDisplayName(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in DisplayProperties)
        {
            if (item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(value.GetString()))
            {
                return value.GetString()!.Trim();
            }
        }
        return null;
    }

    private static int? ReadInt(JsonElement item, string propertyName) =>
        item.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var v)
            ? v
            : null;

    private static decimal? ReadDecimal(JsonElement item, string propertyName) =>
        item.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var v)
            ? v
            : null;
}
