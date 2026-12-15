using System.Diagnostics;
using System.Text.Json;
using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Application.Services.Agent.Todos;
using EsCode.Domain.Entities;
using EsCode.Domain.Enums;

namespace EsCode.Application.Services.Agent;

/// <summary>
/// Executes the tool calls of one model round: batches concurrency-safe calls, applies the plan write
/// guard, captures proposed diffs, feeds results back into the conversation, consults the loop guard and
/// enforces the per-turn round and tool-call budgets (<see cref="TurnLimits"/>).
/// </summary>
public sealed class ToolLoopRunner : IToolLoopRunner
{
    private const string PlanModeWriteHint =
        "\nPLAN MODE: file-writing tools are not available here and must not be called again. Do not save the plan yourself: " +
        "write the complete plan as your normal chat answer and EsCode saves it under plans/ automatically.";

    private readonly IToolBroker _toolBroker;
    private readonly IMultiAgentManager _multiAgentManager;
    private readonly IChatRepository _chatRepository;

    public ToolLoopRunner(IToolBroker toolBroker, IMultiAgentManager multiAgentManager, IChatRepository chatRepository)
    {
        _toolBroker = toolBroker;
        _multiAgentManager = multiAgentManager;
        _chatRepository = chatRepository;
    }

    public async IAsyncEnumerable<AgentStreamEvent> RunAsync(
        AgentTurnState state,
        string turnContent,
        List<LlmToolCall> toolCalls,
        int iteration)
    {
        // Tool-call budget: only what is left of it runs; the turn is stopped below once it is used up.
        int remainingToolCalls = Math.Max(1, state.Limits.MaxToolCalls - state.ModelToolCallCount);
        if (toolCalls.Count > remainingToolCalls)
        {
            toolCalls = toolCalls.Take(remainingToolCalls).ToList();
        }
        state.ModelToolCallCount += toolCalls.Count;

        state.LlmMessages.Add(new LlmChatMessage("assistant", turnContent, ToolCalls: toolCalls));

        if (!state.UserMessagePersisted)
        {
            await _chatRepository.AppendMessageAsync(state.UserMessage, state.LinkedCt);
            state.UserMessagePersisted = true;
        }

        var toolContext = state.CreateToolContext();
        var outcomesForLoopGuard = new List<(string ToolName, string ArgumentsJson, bool Allowed, bool Success, string? ModifiedPath, string? ProposedSha256, string? ResultContent)>();

        foreach (var batch in PartitionIntoExecutionBatches(toolCalls))
        {
            foreach (var call in batch)
            {
                yield return new AgentStreamEvent("tool_start", Tool: new ToolExecutionRecord
                {
                    CallId = call.Id,
                    ToolName = call.Name,
                    ArgumentsJson = call.ArgumentsJson
                });
            }

            long batchStartMs = state.Trace.ElapsedMs;
            var batchSw = Stopwatch.StartNew();
            (ToolExecutionRecord Record, List<PendingDiffChange> Diffs)[] batchResults;
            if (batch.Count > 1)
            {
                batchResults = await Task.WhenAll(batch.Select(c =>
                    ExecuteToolAsync(c, toolContext, state.IsApprovedPlanExecution, state.ApprovedPlanPath, state.LinkedCt)));
            }
            else
            {
                batchResults = new[]
                {
                    await ExecuteToolAsync(batch[0], toolContext, state.IsApprovedPlanExecution, state.ApprovedPlanPath, state.LinkedCt)
                };
            }
            batchSw.Stop();
            state.TotalToolMs += batchSw.ElapsedMilliseconds;

            for (int idx = 0; idx < batch.Count; idx++)
            {
                var call = batch[idx];
                var (execRecord, diffsFromCall) = batchResults[idx];
                var updatedTodos = TodoTurnUpdate.Apply(state, call, execRecord);
                state.ExecutedTools.Add(execRecord);
                Observability.SecretSourceMarker.Mark(call, execRecord, state.OpenWorkspace.Roots.Count > 0 ? state.OpenWorkspace.Roots.Select(r => r.Path).ToList() : [state.Workspace]);
                state.Trace.RecordToolCall(call, execRecord, batchStartMs);

                _multiAgentManager.UpdateJob(state.MainJob.Id, j =>
                {
                    j.Logs.Add($"[{DateTime.UtcNow:HH:mm:ss}] Tool {call.Name} -> {(execRecord.Success ? "OK" : "ERR")} ({execRecord.DurationMs}ms)");
                    foreach (var df in diffsFromCall)
                    {
                        if (!j.ModifiedFiles.Contains(df.RelativePath))
                        {
                            j.ModifiedFiles.Add(df.RelativePath);
                        }
                    }
                });

                yield return new AgentStreamEvent("tool_result", Tool: execRecord);
                foreach (var hookRun in execRecord.HookRuns ?? [])
                {
                    yield return new AgentStreamEvent("hook", Hook: hookRun);
                }
                if (updatedTodos is not null)
                {
                    yield return new AgentStreamEvent("todos", Todos: updatedTodos);
                }
                foreach (var createdDiff in diffsFromCall)
                {
                    var existingIdx = state.CreatedDiffs.FindIndex(d => d.Id == createdDiff.Id);
                    if (existingIdx >= 0) state.CreatedDiffs[existingIdx] = createdDiff;
                    else state.CreatedDiffs.Add(createdDiff);
                    state.PendingUnverifiedDiffs = true;
                    yield return new AgentStreamEvent("diff_created", Diff: createdDiff);
                }

                var firstDiff = diffsFromCall.FirstOrDefault();
                outcomesForLoopGuard.Add((
                    call.Name,
                    call.ArgumentsJson,
                    execRecord.Allowed,
                    execRecord.Success,
                    firstDiff?.RelativePath,
                    firstDiff?.ProposedSha256,
                    execRecord.ResultContent));

                state.LlmMessages.Add(new LlmChatMessage(
                    "tool",
                    execRecord.ResultContent,
                    ToolCallId: call.Id,
                    Name: call.Name));
            }
        }

        // Evaluate Stuck / Infinite Loop Guard!
        state.LoopGuard.RecordIterationCalls(outcomesForLoopGuard);
        if (state.LoopGuard.IsStuck)
        {
            state.StoppedByLoopGuard = true;
            state.StopReason = state.LoopGuard.StuckKind;
            yield return state.AppendDelta(
                $"\n\n> 🛑 **{state.LoopGuard.StuckReason}** Yapılan değişiklikler korunarak işlem güvenli şekilde durduruldu.");
            yield break;
        }
        if (state.LoopGuard.ConsumeSoftRecoveryHint() is { } recoveryHint)
        {
            state.LlmMessages.Add(new LlmChatMessage("user", recoveryHint));
        }

        // Prune duplicate file reads and stale oversized tool outputs before the next LLM call.
        TurnContextPruner.PruneInTurn(state);

        if (state.Request.Background is { } background &&
            state.TotalPromptTokens + state.TotalCompletionTokens >= background.TokenBudget)
        {
            state.BudgetExhausted = true;
            state.StopReason = TurnStopReasons.TokenBudget;
            state.MaxIterations = iteration + 1;
            yield return state.AppendDelta("\n\n> 🛑 **Arka plan işinin token bütçesi doldu.** Yapılan değişiklikler korunarak iş durduruldu.");
            yield break;
        }

        if (state.ModelToolCallCount >= state.Limits.MaxToolCalls)
        {
            state.BudgetExhausted = true;
            state.StopReason = TurnStopReasons.ToolCallLimit;
            state.MaxIterations = iteration + 1; // ends the round loop after this round
            yield break;
        }

        // Dynamic Productive Continuation: never cut off an actively progressing build at 10-18 rounds.
        // Keep extending up to the hard ceiling as long as ToolLoopGuard confirms genuine forward progress.
        // Read-only modes are not extended: every new read looks like progress, so exploration would never
        // have to converge (issue #38). Their turn closes with a tool-less answer instead.
        if (iteration == state.MaxIterations - 1)
        {
            if (!state.IsReadOnlyMode && state.LoopGuard.HasRecentForwardProgress && state.MaxIterations < state.HardMaxIterations)
            {
                state.MaxIterations = Math.Min(state.HardMaxIterations, state.MaxIterations + 25);
            }
            else
            {
                state.BudgetExhausted = true;
                state.StopReason = TurnStopReasons.RoundLimit;
            }
        }
    }

    public List<List<LlmToolCall>> PartitionIntoExecutionBatches(List<LlmToolCall> calls)
    {
        var batches = new List<List<LlmToolCall>>();
        List<LlmToolCall>? currentParallelBatch = null;

        foreach (var call in calls)
        {
            if (_toolBroker.IsToolConcurrencySafe(call.Name))
            {
                currentParallelBatch ??= new List<LlmToolCall>();
                currentParallelBatch.Add(call);
            }
            else
            {
                if (currentParallelBatch is { Count: > 0 })
                {
                    batches.Add(currentParallelBatch);
                    currentParallelBatch = null;
                }
                batches.Add(new List<LlmToolCall> { call });
            }
        }

        if (currentParallelBatch is { Count: > 0 })
        {
            batches.Add(currentParallelBatch);
        }

        return batches;
    }

    public async Task<(ToolExecutionRecord Record, List<PendingDiffChange> Diffs)> ExecuteToolAsync(
        LlmToolCall call,
        ToolExecutionContext context,
        bool isApprovedPlanExecution,
        string? approvedPlanPath,
        CancellationToken ct = default)
    {
        if (!ModelCapabilityService.TryValidateToolArgumentsJson(call.ArgumentsJson, out var jsonError))
        {
            return Blocked(call, $"Invalid tool arguments for '{call.Name}': {jsonError} Re-send valid JSON object arguments.");
        }

        // Hard Write-Guard: Prevent Agent from creating another plan file under `plans/` during Approved Plan Execution!
        if (isApprovedPlanExecution &&
            (call.Name.Equals("write_file", StringComparison.OrdinalIgnoreCase) ||
             call.Name.Equals("edit_file", StringComparison.OrdinalIgnoreCase)))
        {
            if (TargetsPlansFolder(call.ArgumentsJson))
            {
                return Blocked(call, $"Plan Guard Blocked: The plan is ALREADY saved and approved at '{approvedPlanPath}'. Do NOT create or edit files inside 'plans/'! Immediately write the actual application source code files (e.g. package.json, src/..., etc.)!");
            }
        }
        else if (isApprovedPlanExecution && call.Name.Equals("batch_write_files", StringComparison.OrdinalIgnoreCase))
        {
            if (AllBatchFilesTargetPlansFolder(call.ArgumentsJson))
            {
                return Blocked(call, $"Plan Guard Blocked: Do NOT write plan files under 'plans/'! The plan at '{approvedPlanPath}' is ALREADY approved — write actual project source files now!");
            }
        }

        var record = await _toolBroker.ExecuteToolAsync(call, context, ct);
        var diffs = new List<PendingDiffChange>();

        // A model in Plan mode that tries to save its plan with a write tool is told what to do instead;
        // the bare "permission denied" gave it no way out and it kept trying.
        if (!record.Allowed && context.ActiveMode.ModeType == AgentModeType.Plan && IsFileWriteTool(call.Name))
        {
            record.ResultContent += PlanModeWriteHint;
        }

        if (record.ResultContent.Contains("\"__diffs\":", StringComparison.Ordinal) ||
            record.ResultContent.Contains("\"__diff\":", StringComparison.Ordinal))
        {
            try
            {
                using var doc = JsonDocument.Parse(record.ResultContent);
                if (doc.RootElement.TryGetProperty("__diffs", out var diffsElem) && diffsElem.ValueKind == JsonValueKind.Array)
                {
                    var parsedList = JsonSerializer.Deserialize<List<PendingDiffChange>>(diffsElem.GetRawText());
                    if (parsedList is not null) diffs.AddRange(parsedList);
                }
                else if (doc.RootElement.TryGetProperty("__diff", out var diffElem))
                {
                    var single = JsonSerializer.Deserialize<PendingDiffChange>(diffElem.GetRawText());
                    if (single is not null) diffs.Add(single);
                }

                if (doc.RootElement.TryGetProperty("message", out var msgElem))
                {
                    record.ResultContent = msgElem.GetString() ?? record.ResultContent;
                }
            }
            catch
            {
                // Keep raw tool output
            }
        }

        return (record, diffs);
    }

    private static bool IsFileWriteTool(string toolName) =>
        toolName.Equals("write_file", StringComparison.OrdinalIgnoreCase) ||
        toolName.Equals("edit_file", StringComparison.OrdinalIgnoreCase) ||
        toolName.Equals("batch_write_files", StringComparison.OrdinalIgnoreCase);

    private static (ToolExecutionRecord Record, List<PendingDiffChange> Diffs) Blocked(LlmToolCall call, string reason) =>
        (new ToolExecutionRecord
        {
            CallId = call.Id,
            ToolName = call.Name,
            ArgumentsJson = call.ArgumentsJson,
            Allowed = false,
            Success = false,
            DurationMs = 1,
            ResultContent = reason
        }, new List<PendingDiffChange>());

    private static bool TargetsPlansFolder(string argumentsJson)
    {
        if (string.IsNullOrWhiteSpace(argumentsJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name is "path" or "file_path" or "filePath" or "filename" or "file" &&
                    prop.Value.ValueKind == JsonValueKind.String)
                {
                    // "root:plans/x.md" targets the plans folder of that root just the same.
                    WorkspaceAddress.TrySplit(prop.Value.GetString(), out _, out var addressPath);
                    var p = addressPath.Replace('\\', '/').TrimStart('.', '/');
                    if (p.StartsWith("plans/", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static bool AllBatchFilesTargetPlansFolder(string argumentsJson)
    {
        if (string.IsNullOrWhiteSpace(argumentsJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            if (!doc.RootElement.TryGetProperty("files", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return false;

            int total = 0, inPlans = 0;
            foreach (var item in arr.EnumerateArray())
            {
                total++;
                if (TargetsPlansFolder(item.GetRawText())) inPlans++;
            }
            return total > 0 && total == inPlans;
        }
        catch { }
        return false;
    }
}
