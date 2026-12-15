using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Application.Services;
using EsCode.Application.Services.Agent;
using EsCode.Domain.Entities;

namespace EsCode.Tests.Agent;

/// <summary>
/// A slow restore point (large or OneDrive folders) must not leave the chat on "thinking" in silence: the model's
/// first round runs meanwhile, tools wait for the snapshot, and the user is told what is going on.
/// </summary>
public sealed class SlowCheckpointTurnTests
{
    private sealed class SlowCheckpoints(TimeSpan delay) : ICheckpointService
    {
        public int Captures;

        public async Task<CheckpointCaptureResult> CaptureForTurnAsync(string sessionId, string messageId, Workspace workspace, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Captures);
            await Task.Delay(delay, ct);
            return new CheckpointCaptureResult();
        }

        public Task<CheckpointListResult?> ListAsync(string sessionId, CancellationToken ct = default) => Task.FromResult<CheckpointListResult?>(null);
        public Task<CheckpointPreviewResult> PreviewAsync(string sessionId, string checkpointId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CheckpointRestoreResult> RestoreAsync(string sessionId, string checkpointId, bool restoreChat, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteForSessionAsync(string sessionId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<int> PruneAsync(DateTime olderThanUtc, CancellationToken ct = default) => Task.FromResult(0);
    }

    [Fact]
    public async Task SlowSnapshot_ModelStartsAtOnce_ToolsWait_AndTheUserIsTold()
    {
        var checkpoints = new SlowCheckpoints(TimeSpan.FromSeconds(4));
        using var host = new AgentTestHost(checkpoints: checkpoints);
        File.WriteAllText(Path.Combine(host.Workspace, "notes.txt"), "hello");
        host.Llm.EnqueueToolCalls(("read_file", "{\"path\":\"notes.txt\"}"));
        host.Llm.EnqueueText("Read it.");

        var events = await AgentTestHost.CollectAsync(host.Get<IAgentOrchestrator>().RunChatTurnAsync(
            new ChatTurnRequest("slow-1", "Read notes.txt", "agent", "local-lmstudio", "mock-model", host.Workspace)));

        Assert.Equal(1, checkpoints.Captures);
        var types = events.Select(e => e.Type).ToList();
        var notice = events.FindIndex(e => e.Type == "checkpoint_wait" && e.Text == PendingTurnCheckpoint.WaitNotice);
        var firstTool = types.IndexOf("tool_start");
        Assert.True(notice >= 0, string.Join(' ', types));
        Assert.True(firstTool > notice, "a tool ran before the restore point was ready: " + string.Join(' ', types));
        Assert.Equal("done", types[^1]);
    }

    [Fact]
    public async Task FastSnapshot_SaysNothingExtra()
    {
        var checkpoints = new SlowCheckpoints(TimeSpan.Zero);
        using var host = new AgentTestHost(checkpoints: checkpoints);
        host.Llm.EnqueueText("Hi.");

        var events = await AgentTestHost.CollectAsync(host.Get<IAgentOrchestrator>().RunChatTurnAsync(
            new ChatTurnRequest("fast-1", "Hello", "ask", "local-lmstudio", "mock-model", host.Workspace)));

        Assert.DoesNotContain(events, e => e.Type == "checkpoint_wait" && e.Text == PendingTurnCheckpoint.WaitNotice);
        Assert.Equal("done", events[^1].Type);
    }

    [Fact]
    public async Task TurnCheckpointsOff_TakesNoSnapshot()
    {
        var checkpoints = new SlowCheckpoints(TimeSpan.FromSeconds(10));
        using var host = new AgentTestHost(checkpoints: checkpoints);
        var settingsService = host.Get<ISettingsService>();
        var settings = await settingsService.GetSettingsAsync();
        settings.TurnCheckpointsEnabled = false;
        await settingsService.SaveSettingsAsync(settings);
        File.WriteAllText(Path.Combine(host.Workspace, "notes.txt"), "hello");
        host.Llm.EnqueueToolCalls(("read_file", "{\"path\":\"notes.txt\"}"));
        host.Llm.EnqueueText("Read it.");

        var started = DateTime.UtcNow;
        var events = await AgentTestHost.CollectAsync(host.Get<IAgentOrchestrator>().RunChatTurnAsync(
            new ChatTurnRequest("off-1", "Read notes.txt", "agent", "local-lmstudio", "mock-model", host.Workspace)));

        Assert.Equal(0, checkpoints.Captures);
        Assert.DoesNotContain(events, e => e.Type is "checkpoint" or "checkpoint_wait");
        Assert.Equal("done", events[^1].Type);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(8));
    }
}
