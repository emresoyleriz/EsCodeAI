using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Application.Services;

namespace EsCode.Tests.Agent;

/// <summary>
/// Models without native tools (LCW GPT) often paste the file into the chat first; the agent then makes them write
/// it. The pasted code must not stay in the chat (shown and saved twice): it is taken out again.
/// </summary>
public sealed class PastedCodeRetractionTests
{
    [Fact]
    public async Task CodePastedIntoChat_IsRemovedFromTheAnswer_AndWrittenToTheFile()
    {
        using var host = new AgentTestHost();
        host.Llm.EnqueueText("Dosyayı hazırladım:\n```json\n{\n  \"a\": 1,\n  \"b\": 2,\n  \"c\": 3,\n  \"d\": 4,\n  \"e\": 5\n}\n```\n");
        host.Llm.EnqueueToolCalls(("write_file", "{\"path\":\"data.json\",\"content\":\"{\\\"a\\\": 1}\"}"));
        host.Llm.EnqueueText("data.json kaydedildi.");

        var events = await AgentTestHost.CollectAsync(host.Get<IAgentOrchestrator>().RunChatTurnAsync(
            new ChatTurnRequest("paste-1", "data.json oluştur", "agent", "local-lmstudio", "mock-model", host.Workspace)));

        var replace = Assert.Single(events, e => e.Type == "text_replace");
        Assert.DoesNotContain("```json", replace.Text ?? string.Empty);
        Assert.Contains(events, e => e.Type == "notice" && e.Text == AgentOrchestrator.CodeMovedToFileNotice);
        Assert.Contains(events, e => e.Type == "tool_start" && e.Tool?.ToolName == "write_file");

        var session = await host.Get<IChatRepository>().GetSessionAsync("paste-1");
        var answer = session!.Messages.Last(m => m.Role == "assistant").Content;
        Assert.DoesNotContain("```json", answer);
        Assert.Contains("data.json kaydedildi.", answer);
    }
}
