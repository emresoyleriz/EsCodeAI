using EsCode.Application.Models;
using EsCode.Infrastructure.Llm;

namespace EsCode.Tests.Llm;

/// <summary>Parsing of the LCW GPT answer: Vercel AI SDK data stream, `data:` SSE fallback and plain JSON.</summary>
public sealed class LcwGptStreamParserTests
{
    private static List<LlmStreamChunk> Feed(LcwGptStreamParser parser, params string[] lines)
    {
        var chunks = new List<LlmStreamChunk>();
        foreach (var line in lines) chunks.AddRange(parser.ParseLine(line));
        chunks.AddRange(parser.Complete());
        return chunks;
    }

    [Fact]
    public void VercelDataStream_TextReasoningFinishAndUsage()
    {
        var chunks = Feed(
            new LcwGptStreamParser(),
            "f:{\"messageId\":\"msg-1\"}",
            "g:\"thinking \"",
            "0:\"Merhaba \"",
            "0:\"dünya\\n\"",
            "e:{\"finishReason\":\"stop\",\"usage\":{\"promptTokens\":11,\"completionTokens\":3},\"isContinued\":false}",
            "d:{\"finishReason\":\"stop\",\"usage\":{\"promptTokens\":12,\"completionTokens\":4}}");

        Assert.Equal("Merhaba dünya\n", string.Concat(chunks.Select(c => c.ContentDelta)));
        Assert.Equal("thinking ", string.Concat(chunks.Select(c => c.ReasoningDelta)));
        var usage = Assert.Single(chunks, c => c.PromptTokens.HasValue);
        Assert.Equal(12, usage.PromptTokens);
        Assert.Equal(4, usage.CompletionTokens);
        Assert.Equal("stop", usage.FinishReason);
    }

    [Fact]
    public void DataPart_TokenUsage_IsReported_OtherItemsIgnored()
    {
        var chunks = Feed(
            new LcwGptStreamParser(),
            "2:[{\"type\":\"chatId\",\"content\":\"abc\"}]",
            "0:\"ok\"",
            "2:[{\"type\":\"tokenUsage\",\"content\":{\"promptTokens\":100,\"completionTokens\":7}}]");

        Assert.Equal("ok", string.Concat(chunks.Select(c => c.ContentDelta)));
        var usage = Assert.Single(chunks, c => c.PromptTokens.HasValue);
        Assert.Equal(100, usage.PromptTokens);
        Assert.Equal(7, usage.CompletionTokens);
    }

    [Fact]
    public void ErrorPart_Throws()
    {
        var parser = new LcwGptStreamParser();
        parser.ParseLine("0:\"partial\"");

        var error = Assert.Throws<LlmApiException>(() => parser.ParseLine("3:\"Model quota exceeded\""));

        Assert.Contains("Model quota exceeded", error.ProviderMessage, StringComparison.Ordinal);
        Assert.Null(error.StatusCode);
        Assert.False(error.IsRetryable);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0:not-json")]
    [InlineData("0:")]
    [InlineData("garbage without prefix")]
    [InlineData("hello: world")]
    [InlineData("8:[{\"annotation\":1}]")]
    [InlineData("e:\"not an object\"")]
    [InlineData("2:{\"type\":\"tokenUsage\"}")]
    [InlineData("data: {broken")]
    [InlineData("data: [DONE]")]
    [InlineData(":keep-alive")]
    public void MalformedOrUnknownLines_AreIgnored(string line)
    {
        var parser = new LcwGptStreamParser();

        Assert.Empty(parser.ParseLine(line));
        Assert.Empty(parser.Complete());
    }

    [Fact]
    public void MissingUsage_ReportsNoUsageChunk()
    {
        var chunks = Feed(new LcwGptStreamParser(), "0:\"hi\"");

        Assert.All(chunks, c => Assert.Null(c.PromptTokens));
    }

    [Fact]
    public void SseDataLines_FallBackToOpenAiShape()
    {
        var chunks = Feed(
            new LcwGptStreamParser(),
            "data: {\"choices\":[{\"delta\":{\"content\":\"Hel\"}}]}",
            "",
            "data: {\"choices\":[{\"delta\":{\"content\":\"lo\"}}],\"usage\":{\"prompt_tokens\":5,\"completion_tokens\":2}}",
            "data: [DONE]");

        Assert.Equal("Hello", string.Concat(chunks.Select(c => c.ContentDelta)));
        var usage = Assert.Single(chunks, c => c.PromptTokens.HasValue);
        Assert.Equal(5, usage.PromptTokens);
    }

    [Fact]
    public void SseDataLines_CarryingDataStreamParts_AreUnderstood()
    {
        var chunks = Feed(new LcwGptStreamParser(), "data: 0:\"wrapped\"");

        Assert.Equal("wrapped", string.Concat(chunks.Select(c => c.ContentDelta)));
    }

    [Fact]
    public void NonStreamingBody_MessageAndTokenUsage()
    {
        var parser = new LcwGptStreamParser();
        var chunks = parser.ParseNonStreamingBody(
            "{\"message\":\"Tam yanıt\\nikinci satır\",\"tokenUsage\":{\"promptTokens\":9,\"completionTokens\":4}}");
        chunks.AddRange(parser.Complete());

        Assert.Equal("Tam yanıt\nikinci satır", string.Concat(chunks.Select(c => c.ContentDelta)));
        Assert.Equal(9, Assert.Single(chunks, c => c.PromptTokens.HasValue).PromptTokens);
    }

    [Fact]
    public void NonStreamingBody_ErrorObject_Throws()
    {
        var error = Assert.Throws<LlmApiException>(
            () => new LcwGptStreamParser().ParseNonStreamingBody("{\"error\":{\"message\":\"invalid modelKey\"}}"));

        Assert.Contains("invalid modelKey", error.ProviderMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void NonStreamingBody_ErrorCodeAndMessageAtRoot_ThrowsInsteadOfTreatingMessageAsReply()
    {
        var error = Assert.Throws<LlmApiException>(
            () => new LcwGptStreamParser().ParseNonStreamingBody(
                "{\"error\":\"UNAUTHORIZED\",\"message\":\"Missing or invalid authorization header\"}"));

        Assert.Contains("UNAUTHORIZED", error.ProviderMessage, StringComparison.Ordinal);
        Assert.Contains("Missing or invalid authorization header", error.ProviderMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void NonStreamingBody_NotJson_YieldsNothing()
    {
        Assert.Empty(new LcwGptStreamParser().ParseNonStreamingBody("<html>"));
    }

    [Fact]
    public void DataStream_TextObjectShape_IsAccepted()
    {
        var chunks = Feed(new LcwGptStreamParser(), """0:{"type":"text","text":"Merhaba"}""");

        Assert.Equal("Merhaba", string.Concat(chunks.Select(c => c.ContentDelta)));
    }
}
