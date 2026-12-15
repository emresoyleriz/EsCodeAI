using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EsCode.Application.Models;

namespace EsCode.Infrastructure.Llm;

/// <summary>
/// Builds the request of the LCW GPT gateway (<c>POST {root}/api/service/message</c>): <c>message</c>,
/// <c>modelKey</c>, <c>systemPrompt</c>, <c>temperature</c>. How the conversation is placed into
/// <c>systemPrompt</c> and <c>message</c> is decided by <see cref="LcwGptPromptLayout"/>.
/// </summary>
internal static class LcwGptRequestBuilder
{
    public const string MessagePath = "/api/service/message";
    public const string ModelsPath = "/api/service/models";
    public const string DefaultModelKey = "gemini-2.5-pro";

    private static readonly string[] KnownSuffixes =
    [
        "/api/service/message",
        "/api/service/models",
        "/api/service",
        "/landing",
        "/v1"
    ];

    /// <summary>Host root of the gateway: trimmed, without a trailing '/' or endpoint/landing suffix.</summary>
    public static string ResolveApiRoot(string? baseUrl)
    {
        var root = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
        foreach (var suffix in KnownSuffixes)
        {
            if (root.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                root = root[..^suffix.Length].TrimEnd('/');
                break;
            }
        }
        return root;
    }

    /// <param name="nonce">Marks this request's history block; a fresh one per request (<see cref="LcwGptPromptLayout.NewNonce"/>).</param>
    public static string BuildBody(
        LlmCompletionRequest request,
        string nonce,
        int maxPromptChars = LcwGptPromptLayout.DefaultMaxPromptChars)
    {
        var (systemPrompt, message) = LcwGptPromptLayout.SplitPrompt(request.Messages, nonce, maxPromptChars);
        var modelKey = !string.IsNullOrWhiteSpace(request.ModelId)
            ? request.ModelId
            : (!string.IsNullOrWhiteSpace(request.Provider.DefaultModel) ? request.Provider.DefaultModel : DefaultModelKey);
        var payload = new Dictionary<string, object?>
        {
            ["message"] = message,
            ["modelKey"] = modelKey,
            ["systemPrompt"] = systemPrompt,
            ["temperature"] = request.Temperature
        };
        return JsonSerializer.Serialize(payload);
    }

    public static HttpRequestMessage Build(string endpoint, string body, string? apiKey)
    {
        var httpReq = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        httpReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        httpReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
        return httpReq;
    }
}
