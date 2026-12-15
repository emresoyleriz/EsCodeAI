using System.Text.Json;
using EsCode.Application.Models;

namespace EsCode.Infrastructure.Llm;

/// <summary>
/// Translates an LCW GPT answer into <see cref="LlmStreamChunk"/>s. The gateway streams the Vercel AI SDK data
/// stream (<c>0:"text"</c>, <c>g:"reasoning"</c>, <c>e:</c>/<c>d:</c> finish + usage, <c>2:[...]</c> data with
/// <c>tokenUsage</c>, <c>3:"error"</c>); classic <c>data: {...}</c> SSE lines are read as OpenAI-like JSON, and a
/// plain JSON body (no stream) through <see cref="ParseNonStreamingBody"/>. Usage is reported once by
/// <see cref="Complete"/>. Unknown or malformed lines are skipped.
/// </summary>
internal sealed class LcwGptStreamParser
{
    private readonly OpenAiStreamParser _sse = new();
    private int? _promptTokens;
    private int? _completionTokens;
    private string? _finishReason;

    public List<LlmStreamChunk> ParseLine(string line)
    {
        var chunks = new List<LlmStreamChunk>();
        var text = line.Trim();
        if (text.Length == 0) return chunks;

        if (text.StartsWith("data:", StringComparison.Ordinal))
        {
            var data = text["data:".Length..].Trim();
            if (data.Length == 0 || data == "[DONE]") return chunks;
            if (TrySplitDataStreamLine(data, out var innerPrefix, out var innerPayload))
            {
                ParseDataStreamPart(innerPrefix, innerPayload, chunks);
            }
            else
            {
                chunks.AddRange(_sse.ParseData(data));
            }
            return chunks;
        }

        if (TrySplitDataStreamLine(text, out var prefix, out var payload))
        {
            ParseDataStreamPart(prefix, payload, chunks);
            return chunks;
        }

        if (text.StartsWith('{'))
        {
            chunks.AddRange(ParseNonStreamingBody(text));
        }
        return chunks;
    }

    /// <summary>A whole JSON answer: <c>message</c> (string or <c>{content}</c>) and <c>tokenUsage</c>; OpenAI shape as a fallback.</summary>
    public List<LlmStreamChunk> ParseNonStreamingBody(string body)
    {
        var chunks = new List<LlmStreamChunk>();
        JsonElement root;
        try
        {
            root = JsonElement.Parse(body);
        }
        catch (JsonException)
        {
            return chunks;
        }

        if (root.ValueKind != JsonValueKind.Object) return chunks;

        if (ReadErrorText(root) is { } error)
        {
            throw new LlmApiException(LlmErrorKind.Unknown, statusCode: null, error);
        }

        var content = ReadMessageText(root);
        if (content is not null)
        {
            if (content.Length > 0) chunks.Add(new LlmStreamChunk(ContentDelta: content));
        }
        else if (root.TryGetProperty("choices", out _))
        {
            chunks.AddRange(_sse.ParseData(body));
        }

        if (root.TryGetProperty("tokenUsage", out var usage)) ReadUsage(usage);
        else if (root.TryGetProperty("usage", out var usage2)) ReadUsage(usage2);
        ReadFinishReason(root);
        return chunks;
    }

    /// <summary>Call once after the answer ended: OpenAI-shaped leftovers, then the usage/finish chunk if any.</summary>
    public List<LlmStreamChunk> Complete()
    {
        var chunks = _sse.Complete();
        if (_promptTokens.HasValue || _completionTokens.HasValue || _finishReason is not null)
        {
            chunks.Add(new LlmStreamChunk(
                PromptTokens: _promptTokens,
                CompletionTokens: _completionTokens,
                FinishReason: _finishReason));
        }
        return chunks;
    }

    /// <summary>A data-stream part is <c>&lt;type&gt;:&lt;json&gt;</c> with a one- or two-character type.</summary>
    private static bool TrySplitDataStreamLine(string text, out string prefix, out string payload)
    {
        prefix = string.Empty;
        payload = string.Empty;
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon is < 1 or > 2) return false;
        for (var i = 0; i < colon; i++)
        {
            if (!char.IsAsciiLetterOrDigit(text[i])) return false;
        }
        prefix = text[..colon];
        payload = text[(colon + 1)..].Trim();
        return true;
    }

    private void ParseDataStreamPart(string prefix, string payload, List<LlmStreamChunk> chunks)
    {
        JsonElement value;
        try
        {
            value = JsonElement.Parse(payload);
        }
        catch (JsonException)
        {
            return;
        }

        switch (prefix)
        {
            case "0":
                if (ReadText(value) is { Length: > 0 } content) chunks.Add(new LlmStreamChunk(ContentDelta: content));
                break;
            case "g":
                if (ReadText(value) is { Length: > 0 } reasoning) chunks.Add(new LlmStreamChunk(ReasoningDelta: reasoning));
                break;
            case "e":
            case "d":
                if (value.ValueKind == JsonValueKind.Object)
                {
                    ReadFinishReason(value);
                    if (value.TryGetProperty("usage", out var usage)) ReadUsage(usage);
                }
                break;
            case "2":
                ReadDataArray(value);
                break;
            case "3":
                throw new LlmApiException(
                    LlmErrorKind.Unknown,
                    statusCode: null,
                    ReadText(value) ?? ReadErrorText(value) ?? value.GetRawText());
            default:
                // f: message id, 8: annotations, 9/a/b/c: native tool parts, h/i/j/k: sources and files: not used.
                break;
        }
    }

    private void ReadDataArray(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array) return;
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object &&
                item.TryGetProperty("type", out var type) &&
                type.ValueKind == JsonValueKind.String &&
                string.Equals(type.GetString(), "tokenUsage", StringComparison.OrdinalIgnoreCase) &&
                item.TryGetProperty("content", out var content))
            {
                ReadUsage(content);
            }
        }
    }

    private void ReadUsage(JsonElement usage)
    {
        if (usage.ValueKind != JsonValueKind.Object) return;
        if (ReadInt(usage, "promptTokens", "inputTokens", "prompt_tokens", "input_tokens") is { } prompt) _promptTokens = prompt;
        if (ReadInt(usage, "completionTokens", "outputTokens", "completion_tokens", "output_tokens") is { } completion)
        {
            _completionTokens = completion;
        }
    }

    private void ReadFinishReason(JsonElement value)
    {
        if (value.TryGetProperty("finishReason", out var reason) && reason.ValueKind == JsonValueKind.String)
        {
            _finishReason = reason.GetString();
        }
    }

    private static int? ReadInt(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var v))
            {
                return v;
            }
        }
        return null;
    }

    private static string? ReadText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Object => ReadStringProperty(value, "text", "textDelta", "delta", "content", "reasoning"),
        _ => null
    };

    private static string? ReadStringProperty(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                var text = prop.GetString();
                if (!string.IsNullOrEmpty(text)) return text;
            }
        }
        return null;
    }

    private static string? ReadMessageText(JsonElement root)
    {
        if (!root.TryGetProperty("message", out var message)) return null;
        return message.ValueKind switch
        {
            JsonValueKind.String => message.GetString() ?? string.Empty,
            JsonValueKind.Object when message.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String =>
                c.GetString() ?? string.Empty,
            _ => null
        };
    }

    private static string? ReadErrorText(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("error", out var error)) return null;
        return error.ValueKind switch
        {
            JsonValueKind.String => value.TryGetProperty("message", out var rootMsg) &&
                                    rootMsg.ValueKind == JsonValueKind.String &&
                                    !string.IsNullOrWhiteSpace(rootMsg.GetString()) &&
                                    !string.Equals(error.GetString(), rootMsg.GetString(), StringComparison.Ordinal)
                ? $"{error.GetString()}: {rootMsg.GetString()}"
                : error.GetString(),
            JsonValueKind.Object when error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String => m.GetString(),
            JsonValueKind.Null or JsonValueKind.False => null,
            _ => error.GetRawText()
        };
    }
}
