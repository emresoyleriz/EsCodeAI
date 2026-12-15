using System.Net;
using System.Text;
using EsCode.Application.Interfaces;
using EsCode.Domain.Enums;
using EsCode.Infrastructure.Llm;
using EsCode.Tests.Agent;
using EsCode.Tests.Agent.Regression;

namespace EsCode.Tests.Llm;

/// <summary>
/// End-to-end agent turn over the real LCW GPT HTTP client (scripted handler). Guards against buffering the whole
/// streaming body when Content-Type is application/json, which left the chat UI on "thinking" with no deltas.
/// </summary>
public sealed class LcwGptChatTurnTests : IDisposable
{
    private const string FakeKey = "sk_FAKEKEY0123456789abcdef";

    private readonly FakeLlmHttpHandler _handler = new();
    private readonly LcwGptLlmClient _lcwClient;
    private readonly AgentTestHost _host;

    public LcwGptChatTurnTests()
    {
        _lcwClient = new LcwGptLlmClient(new HttpClient(_handler));
        _host = new AgentTestHost(llmClient: _lcwClient);
    }

    public void Dispose()
    {
        _handler.Dispose();
        _host.Dispose();
    }

    [Fact]
    public async Task AskTurn_StreamsAssistantText_WhenGatewayReturnsVercelDataStream()
    {
        _handler.EnqueueResponse(_ => new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "f:{\"messageId\":\"m\"}\n0:\"LCW \"\n0:\"yanıt\"\ne:{\"finishReason\":\"stop\",\"usage\":{\"promptTokens\":12,\"completionTokens\":2},\"isContinued\":false}\n",
                Encoding.UTF8,
                "application/json")
        });

        var settingsService = _host.Get<ISettingsService>();
        var provider = await settingsService.GetProviderAsync("local-lmstudio");
        Assert.NotNull(provider);
        provider.Kind = LlmProviderKind.LcwGpt;
        provider.BaseUrl = "https://lcw.test";
        provider.DefaultModel = "gemini-2.5-pro";
        await settingsService.SaveProviderAsync(provider, FakeKey);

        var run = await _host.RunTurnAsync(_lcwClient, "ask", "Merhaba");

        Assert.Null(run.Failure);
        Assert.Contains(run.Events, e => e.Type == "delta" && e.Text == "LCW ");
        Assert.Contains(run.Events, e => e.Type == "delta" && e.Text == "yanıt");
        Assert.Equal("done", Assert.Single(run.TerminalEvents).Type);
        Assert.Contains("LCW yanıt", run.Text);
    }
}
