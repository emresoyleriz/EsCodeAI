using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Domain.Entities;

namespace EsCode.Tests.Agent.Regression;

/// <summary>Runs whole turns through the real orchestrator of an <see cref="AgentTestHost"/>.</summary>
public static class TurnHarness
{
    /// <summary>
    /// Runs one turn to its end. An exception that escapes the event stream is captured in
    /// <see cref="TurnRun.Failure"/> instead of being thrown, so a test can assert that none did.
    /// </summary>
    public static async Task<TurnRun> RunTurnAsync(
        this AgentTestHost host,
        ILlmClient llm,
        string modeId,
        string prompt = "Do the task",
        string? sessionId = null,
        string? approvedPlanPath = null,
        string? planToExecute = null,
        string? thinkingLevel = null,
        string? workspaceId = null,
        Action<AgentStreamEvent>? onEvent = null,
        string? permissionMode = null,
        CancellationToken ct = default)
    {
        sessionId ??= "sess-" + Guid.NewGuid().ToString("N")[..10];
        var events = new List<AgentStreamEvent>();
        var trace = new List<string>();
        Exception? failure = null;
        int callsBefore = RequestCount(llm);

        try
        {
            await foreach (var evt in host.Get<IAgentOrchestrator>().RunChatTurnAsync(
                new ChatTurnRequest(
                    sessionId, prompt, modeId, "local-lmstudio", "mock-model",
                    workspaceId is null ? host.Workspace : null,
                    PlanToExecute: planToExecute,
                    ApprovedPlanPath: approvedPlanPath,
                    ThinkingLevel: thinkingLevel,
                    WorkspaceId: workspaceId,
                    PermissionMode: permissionMode),
                ct))
            {
                events.Add(evt);
                // The per-turn checkpoint (issue #13) is covered by its own tests; the trace describes the agent loop.
                if (evt.Type is not ("checkpoint" or "checkpoint_wait")) trace.Add(TurnRun.Describe(evt));
                onEvent?.Invoke(evt);
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        var session = await host.Get<IChatRepository>().GetSessionAsync(sessionId, CancellationToken.None);
        var job = host.Get<IMultiAgentManager>().GetJobs()
            .FirstOrDefault(j => j.SessionId == sessionId && j.ParentJobId is null);
        return new TurnRun(sessionId, events, trace, session, job, RequestCount(llm) - callsBefore, failure);
    }

    public static async Task UpdateSettingsAsync(this AgentTestHost host, Action<AppSettings> change)
    {
        var service = host.Get<ISettingsService>();
        var settings = await service.GetSettingsAsync();
        change(settings);
        await service.SaveSettingsAsync(settings);
    }

    private static int RequestCount(ILlmClient llm) => llm switch
    {
        FuncLlm f => f.Requests.Count,
        AgentTestHost.ScriptedLlm s => s.Requests.Count,
        _ => 0
    };
}
