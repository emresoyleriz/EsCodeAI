using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Application.Services.Agent;
using EsCode.Application.Services.Hooks;
using EsCode.Application.Services.Observability;
using EsCode.Domain.Enums;

namespace EsCode.Application.Services;

/// <summary>
/// Drives one chat turn as a stream of SSE events. The orchestrator only sequences the turn; every
/// concern lives in a collaborator under <c>Services/Agent</c>:
/// turn setup (<see cref="TurnInitializer"/>), model calls (<see cref="LlmTurnStreamer"/>), tool-call
/// extraction (<see cref="IToolCallParser"/>), self-correction (<see cref="SelfCorrectionPolicy"/>),
/// verification (<see cref="IVerificationCoordinator"/>), tool execution (<see cref="IToolLoopRunner"/>),
/// plan files (<see cref="PlanTurnHandler"/>), summarising a full context (<see cref="TurnCompactionStep"/>)
/// and persistence (<see cref="TurnRecorder"/>).
/// </summary>
public sealed class AgentOrchestrator : IAgentOrchestrator
{
    public const string CodeMovedToFileNotice = "Model kodu sohbete yazdı; sohbetten kaldırıldı ve dosyaya yazdırılıyor.";

    public const string RestoreInProgressMessage =
        "Bu çalışma alanında bir geri yükleme sürüyor; bittiğinde mesajı tekrar gönderin.";

    private readonly TurnInitializer _turnInitializer;
    private readonly MultitaskCoordinator _multitaskCoordinator;
    private readonly LlmTurnStreamer _llmTurnStreamer;
    private readonly IToolCallParser _toolCallParser;
    private readonly SelfCorrectionPolicy _selfCorrectionPolicy;
    private readonly IVerificationCoordinator _verificationCoordinator;
    private readonly IToolLoopRunner _toolLoopRunner;
    private readonly PlanTurnHandler _planTurnHandler;
    private readonly TurnRecorder _turnRecorder;
    private readonly QuickActionService _quickActionService;
    private readonly TurnCompactionStep _turnCompactionStep;
    private readonly ICheckpointService _checkpointService;
    private readonly ISessionTurnTracker _turnTracker;
    private readonly HookTurnStep _hookTurnStep;
    private readonly ITurnTraceSink _traceSink;

    public AgentOrchestrator(
        TurnInitializer turnInitializer,
        MultitaskCoordinator multitaskCoordinator,
        LlmTurnStreamer llmTurnStreamer,
        IToolCallParser toolCallParser,
        SelfCorrectionPolicy selfCorrectionPolicy,
        IVerificationCoordinator verificationCoordinator,
        IToolLoopRunner toolLoopRunner,
        PlanTurnHandler planTurnHandler,
        TurnRecorder turnRecorder,
        QuickActionService quickActionService,
        TurnCompactionStep turnCompactionStep,
        ICheckpointService checkpointService,
        ISessionTurnTracker turnTracker,
        HookTurnStep hookTurnStep,
        ITurnTraceSink traceSink)
    {
        _traceSink = traceSink;
        _hookTurnStep = hookTurnStep;
        _checkpointService = checkpointService;
        _turnTracker = turnTracker;
        _turnCompactionStep = turnCompactionStep;
        _turnInitializer = turnInitializer;
        _multitaskCoordinator = multitaskCoordinator;
        _llmTurnStreamer = llmTurnStreamer;
        _toolCallParser = toolCallParser;
        _selfCorrectionPolicy = selfCorrectionPolicy;
        _verificationCoordinator = verificationCoordinator;
        _toolLoopRunner = toolLoopRunner;
        _planTurnHandler = planTurnHandler;
        _turnRecorder = turnRecorder;
        _quickActionService = quickActionService;
    }

    /// <summary>Runs the turn and hands its trace (issue #59) to the background writer once it ends, however it ends.</summary>
    public async IAsyncEnumerable<AgentStreamEvent> RunChatTurnAsync(
        ChatTurnRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var traced = new TracedTurn();
        try
        {
            await foreach (var evt in RunTurnAsync(request, traced, ct))
            {
                traced.State?.Trace.Observe(evt);
                yield return evt;
            }
        }
        finally
        {
            if (traced.State is not null) _traceSink.Submit(traced.State);
        }
    }

    private async IAsyncEnumerable<AgentStreamEvent> RunTurnAsync(
        ChatTurnRequest request,
        TracedTurn traced,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var state = await _turnInitializer.CreateStateAsync(request, ct);
        traced.State = state;
        // Registered until the turn ends: a checkpoint restore is refused on this session and its folders
        // meanwhile, and the turn itself does not start while a restore is rewriting them.
        using var runningTurn = _turnTracker.TryBeginTurn(state.Session.Id, state.OpenWorkspace.Roots.Select(r => r.Path));
        if (runningTurn is null)
        {
            yield return new AgentStreamEvent(
                "error",
                Text: RestoreInProgressMessage,
                Error: new AgentErrorInfo(nameof(LlmErrorKind.Unknown), RestoreInProgressMessage, string.Empty));
            yield break;
        }
        yield return new AgentStreamEvent("session", Text: state.Session.Id);
        foreach (var notice in state.SetupNotices)
        {
            yield return new AgentStreamEvent("notice", Text: notice);
        }

        // User-defined hooks (issue #16): a UserPromptSubmit hook that exits with 2 ends the turn before the model is called.
        await foreach (var evt in _hookTurnStep.BeginTurnAsync(state))
        {
            yield return evt;
        }
        if (state.PromptBlockedByHook is { } blockedMessage)
        {
            yield return new AgentStreamEvent(
                "error",
                Text: blockedMessage,
                Error: new AgentErrorInfo(nameof(LlmErrorKind.Unknown), blockedMessage, string.Empty));
            yield break;
        }

        await _turnInitializer.PrepareContextAndJobAsync(state, ct);
        yield return new AgentStreamEvent("subagent", SubAgent: state.MainJob);

        // Snapshot before tool calls can change files. It can take a long time on large OneDrive workspaces, so it
        // runs in parallel with compaction / the first model round; the event is emitted before tools execute.
        var pendingCheckpoint = new PendingTurnCheckpoint(state.Settings.TurnCheckpointsEnabled
            // Not tied to the turn's cancellation: stopping the turn must not throw its restore point away.
            ? _checkpointService.CaptureForTurnAsync(state.Session.Id, state.UserMessage.Id, state.OpenWorkspace, CancellationToken.None)
            : Task.FromResult(new CheckpointCaptureResult()));

        string multitaskSynthesisContext = string.Empty;
        if (state.Mode.ModeType == AgentModeType.Multitask &&
            MultitaskCoordinator.ShouldSpawnSubAgents(state.UserPromptText, state.Workspace))
        {
            // Sub-agents can use tools: the restore point must be taken before they start.
            await foreach (var checkpointEvt in pendingCheckpoint.PublishWhenReadyAsync())
            {
                yield return checkpointEvt;
            }

            await foreach (var subEvt in _multitaskCoordinator.RunAsync(
                state.MainJob, state.UserPromptText, state.Workspace, state.Provider, state.ApiKey, state.ModelId, state.Settings, state.LinkedCt))
            {
                if (subEvt.Type == MultitaskCoordinator.InternalSummaryEventType)
                {
                    multitaskSynthesisContext = subEvt.Text ?? string.Empty;
                }
                else
                {
                    yield return subEvt;
                }
            }
        }

        await foreach (var evt in _turnCompactionStep.RunAsync(state, multitaskSynthesisContext))
        {
            yield return evt;
        }
        if (state.WasCancelled)
        {
            // Stopped: the restore point still counts when it is ready at once (a slow one lands in the list later).
            await foreach (var checkpointEvt in pendingCheckpoint.PublishIfReadyAsync())
            {
                yield return checkpointEvt;
            }
            await _turnRecorder.RecordCancelledAsync(state);
            yield return new AgentStreamEvent("subagent", SubAgent: state.MainJob);
            yield break;
        }

        await _turnInitializer.PrepareConversationAsync(state, multitaskSynthesisContext);

        try
        {
            for (int iteration = 0; iteration < state.MaxIterations; iteration++)
            {
                var textMark = state.FullAssistantText.Length;
                var turn = new LlmTurnResult();
                await foreach (var evt in _llmTurnStreamer.StreamAsync(state, turn))
                {
                    yield return evt;
                }

                if (state.WasCancelled)
                {
                    // Stopped: the restore point still counts when it is ready at once (a slow one lands in the list later).
                    await foreach (var checkpointEvt in pendingCheckpoint.PublishIfReadyAsync())
                    {
                        yield return checkpointEvt;
                    }
                    await _turnRecorder.RecordCancelledAsync(state);
                    yield return new AgentStreamEvent("subagent", SubAgent: state.MainJob);
                    yield break;
                }

                if (turn.Error is not null)
                {
                    // The restore point was taken for this turn; it stays usable even though the model failed.
                    await foreach (var checkpointEvt in pendingCheckpoint.PublishWhenReadyAsync())
                    {
                        yield return checkpointEvt;
                    }

                    await _turnRecorder.RecordStreamErrorAsync(state, turn.Error);
                    yield return new AgentStreamEvent("subagent", SubAgent: state.MainJob);
                    yield return new AgentStreamEvent("error", Text: turn.Error.UserMessage, Error: turn.Error);
                    yield break;
                }
                if (state.StoppedByLoopGuard) break;

                var toolCalls = _toolCallParser.ResolveToolCalls(turn.ToolCalls, turn.Content);
                if (toolCalls.Count > 0)
                {
                    await foreach (var checkpointEvt in pendingCheckpoint.PublishWhenReadyAsync())
                    {
                        yield return checkpointEvt;
                    }
                }

                if (toolCalls.Count == 0)
                {
                    var (action, notice) = _selfCorrectionPolicy.Apply(state, turn.Content, iteration);
                    if (state.RetractLastTurnText)
                    {
                        // The model pasted the code into the chat instead of writing the file; it is now asked to
                        // write it. Take the pasted code out of the chat so it is not shown (and saved) twice.
                        state.RetractLastTurnText = false;
                        state.FullAssistantText.Length = Math.Min(textMark, state.FullAssistantText.Length);
                        yield return new AgentStreamEvent("text_replace", Text: state.FullAssistantText.ToString());
                        yield return new AgentStreamEvent("notice", Text: CodeMovedToFileNotice);
                    }
                    if (notice is not null)
                    {
                        yield return state.AppendDelta(notice);
                    }
                    if (action == TurnLoopAction.Retry) continue;
                    if (action == TurnLoopAction.Stop) break;

                    if (_verificationCoordinator.ShouldVerify(state))
                    {
                        await foreach (var evt in _verificationCoordinator.VerifyAsync(state, turn.Content, iteration))
                        {
                            yield return evt;
                        }
                        if (state.VerificationRepairRequested) continue;
                    }

                    await foreach (var evt in _hookTurnStep.RunStopAsync(state, turn.Content, allowContinuation: true))
                    {
                        yield return evt;
                    }
                    if (state.StopHookContinueRequested)
                    {
                        state.ExtendIterationsIfAtLimit(iteration, 1);
                        continue;
                    }

                    break;
                }

                await foreach (var evt in _toolLoopRunner.RunAsync(state, turn.Content, toolCalls, iteration))
                {
                    yield return evt;
                }
                if (state.StoppedByLoopGuard) break;
            }

            await foreach (var checkpointEvt in pendingCheckpoint.PublishWhenReadyAsync())
            {
                yield return checkpointEvt;
            }

            await foreach (var evt in _llmTurnStreamer.StreamBudgetWrapUpAsync(state))
            {
                yield return evt;
            }
            if (state.WasCancelled)
            {
                // Stopped: the restore point still counts when it is ready at once (a slow one lands in the list later).
                await foreach (var checkpointEvt in pendingCheckpoint.PublishIfReadyAsync())
                {
                    yield return checkpointEvt;
                }
                await _turnRecorder.RecordCancelledAsync(state);
                yield return new AgentStreamEvent("subagent", SubAgent: state.MainJob);
                yield break;
            }
            // A turn stopped by a limit or the loop guard still reports its end to the Stop hooks, without a way back.
            await foreach (var evt in _hookTurnStep.RunStopAsync(state, string.Empty, allowContinuation: false))
            {
                yield return evt;
            }
            if (TurnClosingText.ExplainEmptyAnswer(state) is { } emptyAnswerNotice)
            {
                yield return emptyAnswerNotice;
            }
            await foreach (var evt in _planTurnHandler.SaveGeneratedPlanAsync(state))
            {
                yield return evt;
            }
            await foreach (var evt in _planTurnHandler.CompleteApprovedPlanAsync(state))
            {
                yield return evt;
            }

            var assistantMsg = await _turnRecorder.RecordCompletedAsync(state);

            yield return new AgentStreamEvent("subagent", SubAgent: state.MainJob);
            yield return new AgentStreamEvent(
                "usage",
                PromptTokens: state.TotalPromptTokens,
                CompletionTokens: state.TotalCompletionTokens,
                MessageId: assistantMsg.Id,
                CacheReadTokens: state.TotalCacheReadTokens,
                CacheCreationTokens: state.TotalCacheCreationTokens,
                EstimatedCostUsd: state.EstimatedCostUsd,
                ContextUsedTokens: state.ContextUsedTokens,
                ContextLimitTokens: state.AvailableInputBudget);
            yield return new AgentStreamEvent("done", MessageId: assistantMsg.Id, StopReason: state.StopReason);
        }
        finally
        {
            await _turnRecorder.RecoverInterruptedTurnAsync(state);
        }
    }

    public Task<InlineEditResponse> RunInlineEditAsync(InlineEditRequest request, CancellationToken ct = default) =>
        _quickActionService.RunInlineEditAsync(request, ct);

    public Task<string> GenerateCommitMessageAsync(
        string workspaceRoot,
        string? providerId = null,
        string? modelId = null,
        CancellationToken ct = default) =>
        _quickActionService.GenerateCommitMessageAsync(workspaceRoot, providerId, modelId, ct);

    /// <summary>Kept for callers of the original API; see <see cref="TokenBudgetCalculator.Calculate"/>.</summary>
    public static (int AvailableInputTokens, int MaxOutputTokens) CalculateTokenBudgets(
        int contextWindow,
        int? modelMaxOutputTokens,
        int userDesiredMaxTokens) =>
        TokenBudgetCalculator.Calculate(contextWindow, modelMaxOutputTokens, userDesiredMaxTokens);

    /// <summary>Kept for callers of the original API; see <see cref="MultitaskCoordinator.ShouldSpawnSubAgents"/>.</summary>
    public static bool ShouldSpawnMultitaskSubAgents(string userPrompt, string workspace) =>
        MultitaskCoordinator.ShouldSpawnSubAgents(userPrompt, workspace);
}
