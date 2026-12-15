using System.Net;
using System.Text;
using System.Text.Json;
using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Benchmarks.Live;
using EsCode.Domain.Entities;
using EsCode.Domain.Enums;
using EsCode.Infrastructure;
using EsCode.Infrastructure.Llm;
using Microsoft.Extensions.DependencyInjection;

namespace EsCode.Tests.Llm;

/// <summary>
/// The LCW GPT client against a scripted <see cref="FakeLlmHttpHandler"/>. Nothing here talks to the real gateway;
/// the key is a fake.
/// </summary>
public sealed class LcwGptLlmClientTests : IDisposable
{
    private const string BaseUrl = "https://lcw.test/v1/";
    private const string FakeKey = "sk_FAKEKEY0123456789abcdef";

    private readonly FakeLlmHttpHandler _handler = new();
    private readonly RecordingWait _wait = new();

    public void Dispose() => _handler.Dispose();

    private LcwGptLlmClient Client() => new(new HttpClient(_handler), new LlmRetryPolicy(_wait.WaitAsync));

    private static LlmProviderConfig Provider() =>
        new() { Id = "lcw", Kind = LlmProviderKind.LcwGpt, BaseUrl = BaseUrl, DefaultModel = "gemini-3-pro-preview" };

    private static LlmCompletionRequest Request(List<LlmToolDefinition>? tools = null, List<LlmChatMessage>? messages = null) => new(
        Provider(),
        FakeKey,
        "gemini-3-pro-preview",
        messages ?? [new LlmChatMessage("system", "You are EsCode."), new LlmChatMessage("user", "Selam\nnasılsın?")],
        tools);

    private static List<LlmToolDefinition> Tools() =>
        [new("read_file", "Reads a file", new { type = "object", properties = new { path = new { type = "string" } } })];

    private static async Task<List<LlmStreamChunk>> CollectAsync(IAsyncEnumerable<LlmStreamChunk> stream)
    {
        var chunks = new List<LlmStreamChunk>();
        await foreach (var chunk in stream) chunks.Add(chunk);
        return chunks;
    }

    private static HttpResponseMessage Ok(string body, string mediaType) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    [Fact]
    public async Task Stream_PostsToMessageEndpoint_WithBearerAndEventStreamAccept_AndParsesDataStream()
    {
        HttpRequestMessage? seen = null;
        _handler.EnqueueResponse(req =>
        {
            seen = req;
            return Ok("f:{\"messageId\":\"m\"}\n0:\"Mer\"\n0:\"haba\"\n2:[{\"type\":\"tokenUsage\",\"content\":{\"promptTokens\":20,\"completionTokens\":2}}]\nd:{\"finishReason\":\"stop\"}\n", "text/plain");
        });

        var chunks = await CollectAsync(Client().StreamChatAsync(Request()));

        Assert.Equal("https://lcw.test/api/service/message", _handler.RequestUris[0]!.ToString());
        Assert.Equal("Bearer", seen!.Headers.Authorization!.Scheme);
        Assert.Equal(FakeKey, seen.Headers.Authorization.Parameter);
        Assert.Contains(seen.Headers.Accept, a => a.MediaType == "text/event-stream");
        Assert.Equal("Merhaba", string.Concat(chunks.Select(c => c.ContentDelta)));
        var usage = Assert.Single(chunks, c => c.PromptTokens.HasValue);
        Assert.Equal(20, usage.PromptTokens);
        Assert.Equal("stop", usage.FinishReason);

        var body = JsonElement.Parse(_handler.RequestBodies[0]);
        Assert.Equal("Selam\nnasılsın?", body.GetProperty("message").GetString());
        Assert.Equal("gemini-3-pro-preview", body.GetProperty("modelKey").GetString());
    }

    [Fact]
    public async Task Stream_JsonContentType_IsParsedAsOneBody()
    {
        _handler.EnqueueResponse(_ => Ok("{\"message\":\"tek parça\",\"tokenUsage\":{\"promptTokens\":3,\"completionTokens\":2}}", "application/json"));

        var chunks = await CollectAsync(Client().StreamChatAsync(Request()));

        Assert.Equal("tek parça", string.Concat(chunks.Select(c => c.ContentDelta)));
        Assert.Equal(2, Assert.Single(chunks, c => c.CompletionTokens.HasValue).CompletionTokens);
    }

    [Fact]
    public async Task Stream_ApplicationJson_WithVercelNewlineStream_IsReadLineByLine()
    {
        _handler.EnqueueResponse(_ => Ok(
            "f:{\"messageId\":\"m\"}\n0:\"Mer\"\n0:\"haba\"\nd:{\"finishReason\":\"stop\",\"usage\":{\"promptTokens\":4,\"completionTokens\":2}}\n",
            "application/json"));

        var chunks = await CollectAsync(Client().StreamChatAsync(Request()));

        Assert.Equal("Merhaba", string.Concat(chunks.Select(c => c.ContentDelta)));
        Assert.Equal("stop", Assert.Single(chunks, c => c.FinishReason is not null).FinishReason);
    }

    [Fact]
    public async Task Stream_SseDataLines_AreParsed()
    {
        _handler.EnqueueSse("data: {\"choices\":[{\"delta\":{\"content\":\"token\"}}]}\n\ndata: [DONE]\n\n");

        var chunks = await CollectAsync(Client().StreamChatAsync(Request()));

        Assert.Equal("token", string.Concat(chunks.Select(c => c.ContentDelta)));
    }

    [Fact]
    public async Task Tools_UseTextProtocol_InSystemPrompt_WithNotice_AndNoNativeToolsField()
    {
        _handler.EnqueueResponse(_ => Ok("0:\"ok\"\n", "text/plain"));

        var chunks = await CollectAsync(Client().StreamChatAsync(Request(Tools())));

        Assert.Equal(LlmStreamNotice.TextToolProtocolFallback, chunks[0].Notice);
        var body = JsonElement.Parse(_handler.RequestBodies[0]);
        Assert.False(body.TryGetProperty("tools", out _));
        var system = body.GetProperty("systemPrompt").GetString()!;
        Assert.StartsWith("You are EsCode.", system, StringComparison.Ordinal);
        Assert.Contains("## Tool Calling Format", system, StringComparison.Ordinal);
        Assert.Contains("- read_file: Reads a file", system, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tools_WithoutSystemMessage_StillGetInstructions()
    {
        _handler.EnqueueResponse(_ => Ok("0:\"ok\"\n", "text/plain"));

        await CollectAsync(Client().StreamChatAsync(Request(Tools(), [new LlmChatMessage("user", "hi")])));

        var body = JsonElement.Parse(_handler.RequestBodies[0]);
        Assert.Contains("## Tool Calling Format", body.GetProperty("systemPrompt").GetString()!, StringComparison.Ordinal);
        Assert.Equal("hi", body.GetProperty("message").GetString());
    }

    [Fact]
    public async Task EachRequest_UsesAFreshHistoryNonce_AndKeepsHistoryOutOfTheSystemPrompt()
    {
        _handler.EnqueueResponse(_ => Ok("0:\"a\"\n", "text/plain")).EnqueueResponse(_ => Ok("0:\"b\"\n", "text/plain"));
        List<LlmChatMessage> history =
        [
            new("system", "Sys"),
            new("user", "first"),
            new("assistant", "answer"),
            new("user", "second")
        ];

        await CollectAsync(Client().StreamChatAsync(Request(messages: history)));
        await CollectAsync(Client().StreamChatAsync(Request(messages: history)));

        var nonces = _handler.RequestBodies.Select(b =>
        {
            var body = JsonElement.Parse(b);
            Assert.DoesNotContain("first", body.GetProperty("systemPrompt").GetString()!, StringComparison.Ordinal);
            var message = body.GetProperty("message").GetString()!;
            Assert.EndsWith("second", message, StringComparison.Ordinal);
            return System.Text.RegularExpressions.Regex.Match(message, "<conversation_history nonce=\"([0-9a-f]+)\">").Groups[1].Value;
        }).ToList();
        Assert.All(nonces, n => Assert.Equal(16, n.Length));
        Assert.NotEqual(nonces[0], nonces[1]);
    }

    [Fact]
    public async Task NoTools_NoNotice()
    {
        _handler.EnqueueResponse(_ => Ok("0:\"ok\"\n", "text/plain"));

        var chunks = await CollectAsync(Client().StreamChatAsync(Request()));

        Assert.DoesNotContain(chunks, c => c.Notice is not null);
    }

    [Fact]
    public async Task HttpError_IsClassified_AndTheKeyIsRedacted()
    {
        _handler.EnqueueStatus(401, $"{{\"error\":\"invalid key {FakeKey}\"}}");

        var error = await Assert.ThrowsAsync<LlmApiException>(() => CollectAsync(Client().StreamChatAsync(Request())));

        Assert.Equal(LlmErrorKind.Auth, error.Kind);
        Assert.DoesNotContain(FakeKey, error.Message, StringComparison.Ordinal);
        Assert.Contains("[redacted]", error.ProviderMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TransientError_IsRetried()
    {
        _handler.EnqueueStatus(503, "{}").EnqueueResponse(_ => Ok("0:\"ok\"\n", "text/plain"));

        var chunks = await CollectAsync(Client().StreamChatAsync(Request()));

        Assert.Equal(2, _handler.RequestCount);
        Assert.Contains(chunks, c => c.Retry is not null);
        Assert.Equal("ok", string.Concat(chunks.Select(c => c.ContentDelta)));
    }

    [Fact]
    public async Task ErrorPartInStream_Throws_WithTheKeyRedacted()
    {
        _handler.EnqueueResponse(_ => Ok($"0:\"a\"\n3:\"upstream rejected {FakeKey}\"\n", "text/plain"));

        var error = await Assert.ThrowsAsync<LlmApiException>(() => CollectAsync(Client().StreamChatAsync(Request())));

        Assert.Contains("upstream rejected", error.ProviderMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeKey, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallerCancellation_StopsTheRequest()
    {
        using var cts = new CancellationTokenSource();
        _handler.EnqueueResponse(async (_, ct) =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("unreachable");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CollectAsync(Client().StreamChatAsync(Request(), cts.Token)));
        Assert.Equal(1, _handler.RequestCount);
    }

    [Theory]
    [InlineData("[\"gemini-3-pro-preview\",\"gpt-5\"]")]
    [InlineData("[{\"modelKey\":\"gemini-3-pro-preview\"},{\"modelKey\":\"gpt-5\"}]")]
    [InlineData("{\"models\":[{\"key\":\"gemini-3-pro-preview\"},{\"id\":\"gpt-5\"},{\"id\":\"text-embedding-3\"}]}")]
    [InlineData("{\"data\":[{\"name\":\"gemini-3-pro-preview\"},{\"modelKey\":\"gpt-5\"},{\"modelKey\":\"gpt-5\"}]}")]
    [InlineData("{\"result\":{\"items\":[\"gemini-3-pro-preview\",\"gpt-5\"]}}")]
    public async Task DiscoverModels_ReadsSeveralShapes(string json)
    {
        HttpRequestMessage? seen = null;
        _handler.EnqueueResponse(req =>
        {
            seen = req;
            return Ok(json, "application/json");
        });

        var models = await Client().DiscoverModelsAsync(Provider(), FakeKey);

        Assert.Equal("https://lcw.test/api/service/models", _handler.RequestUris[0]!.ToString());
        Assert.Equal(HttpMethod.Get, seen!.Method);
        Assert.Equal(FakeKey, seen.Headers.Authorization!.Parameter);
        Assert.Equal(["gemini-3-pro-preview", "gpt-5"], models.Select(m => m.Id).ToArray());
        Assert.All(models, m => Assert.Equal("lcw", m.ProviderId));
    }

    [Fact]
    public async Task DiscoverModels_SkipsNonChatAndInactiveModels_AndReadsMetadata()
    {
        const string payload = """
            {
              "models": [
                {
                  "modelKey": "gemini-2.5-pro",
                  "displayName": "Gemini Pro 2.5",
                  "category": "reasoning",
                  "isActive": true,
                  "maxChatLength": 200000,
                  "maxMessageOutputTokens": 32000,
                  "inputTokenPrice": 1.25,
                  "outputTokenPrice": 10,
                  "supportsVision": true
                },
                {
                  "modelKey": "embedding-default",
                  "displayName": "Embedding",
                  "category": "embedding",
                  "isActive": true
                },
                {
                  "modelKey": "image-generation",
                  "displayName": "Image Generation",
                  "category": "image-generation",
                  "isActive": true
                },
                {
                  "modelKey": "retired-model",
                  "displayName": "Retired",
                  "category": "fast",
                  "isActive": false
                },
                {
                  "modelKey": "lcwai-risk-analizi",
                  "displayName": "LCW Risk Analizi",
                  "category": "custom",
                  "isActive": true,
                  "maxChatLength": 200000,
                  "maxMessageOutputTokens": 16000,
                  "supportsVision": false
                }
              ]
            }
            """;
        _handler.EnqueueResponse(_ => Ok(payload, "application/json"));

        var models = await Client().DiscoverModelsAsync(Provider(), FakeKey);

        Assert.Equal(["gemini-2.5-pro", "lcwai-risk-analizi"], models.Select(m => m.Id).ToArray());
        var gemini = models[0];
        Assert.Equal("Gemini Pro 2.5", gemini.DisplayName);
        Assert.True(gemini.SupportsVision);
        Assert.Equal(1.25m, gemini.InputPricePerMTok);
        Assert.Equal(10m, gemini.OutputPricePerMTok);
        var custom = models[1];
        Assert.Equal("LCW Risk Analizi", custom.DisplayName);
        Assert.Equal(200_000, custom.ContextWindow);
        Assert.Equal(16_000, custom.MaxOutputTokens);
    }

    [Fact]
    public async Task DiscoverModels_HtmlAnswer_GivesAHelpfulError()
    {
        _handler.EnqueueResponse(_ => Ok("<!DOCTYPE html><html><body>LCW GPT</body></html>", "text/html"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Client().DiscoverModelsAsync(Provider(), FakeKey));

        Assert.Equal(LcwGptLlmClient.HtmlInsteadOfJsonMessage, error.Message);
    }

    [Fact]
    public async Task DiscoverModels_HttpError_IsRedacted()
    {
        _handler.EnqueueStatus(403, $"forbidden for {FakeKey}");

        var error = await Assert.ThrowsAsync<LlmApiException>(() => Client().DiscoverModelsAsync(Provider(), FakeKey));

        Assert.Equal(LlmErrorKind.Auth, error.Kind);
        Assert.DoesNotContain(FakeKey, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestConnection_ReportsModels_AndNeverLeaksTheKey()
    {
        _handler.EnqueueResponse(_ => Ok("[\"gemini-3-pro-preview\"]", "application/json"));
        var (ok, message, _) = await Client().TestConnectionAsync(Provider(), FakeKey, null);
        Assert.True(ok);
        Assert.Contains("'gemini-3-pro-preview' hazır", message, StringComparison.Ordinal);

        _handler.EnqueueStatus(401, $"bad key {FakeKey}");
        var (failed, failure, _) = await Client().TestConnectionAsync(Provider(), FakeKey, null);
        Assert.False(failed);
        Assert.DoesNotContain(FakeKey, failure, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestConnection_WithoutKey_FailsWithoutARequest()
    {
        var (ok, _, _) = await Client().TestConnectionAsync(Provider(), string.Empty, null);

        Assert.False(ok);
        Assert.Equal(0, _handler.RequestCount);
    }

    [Fact]
    public void Factory_ReturnsTheLcwClient_ForKind2()
    {
        using var http = new HttpClient(_handler, disposeHandler: false);
        var factory = new LlmClientFactory(
            [new OpenAiCompatibleLlmClient(http), new AnthropicLlmClient(http), new LcwGptLlmClient(http)]);

        Assert.IsType<LcwGptLlmClient>(factory.CreateClient(LlmProviderKind.LcwGpt));
        Assert.Equal(2, (int)LlmProviderKind.LcwGpt);
    }

    [Fact]
    public void Container_RegistersTheLcwClient()
    {
        var services = new ServiceCollection();
        services.AddEsCodeCore(Path.Combine(Path.GetTempPath(), "escode-lcw-di-" + Guid.NewGuid().ToString("N"), "app.db"));

        Assert.Contains(services, d => d.ServiceType == typeof(ILlmClient) && d.ImplementationType == typeof(LcwGptLlmClient));
    }

    [Fact]
    public void FailureLog_RedactsLcwStyleKeys_ButNotWordsContainingSk()
    {
        Assert.Equal("key [redacted] end", LlmFailureLog.Redact($"key {FakeKey} end"));
        Assert.Equal("task_abcdefghijk", LlmFailureLog.Redact("task_abcdefghijk"));
    }

    [Theory]
    [InlineData("lcw")]
    [InlineData("lcw-gpt")]
    [InlineData("LcwGpt")]
    public void BenchmarkProviderType_MapsToLcwGpt(string providerType)
    {
        var target = LiveProviderConfigLoader.CreateTarget(
            new LiveProviderConfig { ProviderType = providerType, BaseUrl = "https://lcw.invalid", ModelId = "m", ApiKeyEnv = "BENCH_FAKE_LCW_KEY" },
            name => name == "BENCH_FAKE_LCW_KEY" ? FakeKey : null);

        Assert.Equal(LlmProviderKind.LcwGpt, target.Provider.Kind);
        Assert.Equal("lcw-gpt", target.ProviderLabel);
    }
}
