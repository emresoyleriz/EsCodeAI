using System.Diagnostics;
using System.Text;
using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Application.Services.Models;

namespace EsCode.Application.Services.Agent;

/// <summary>Runs model calls for a turn and translates stream chunks into SSE events and token accounting.</summary>
public sealed class LlmTurnStreamer
{
    public const string TextToolProtocolNotice =
        "Bu model yerel araç çağrısını desteklemiyor, metin protokolü kullanılıyor.";

    public const string ThinkingUnsupportedNotice =
        "Bu model düşünme (thinking / reasoning) parametresini desteklemiyor; istek parametresiz gönderildi.";

    private const int MaxTrackedSessions = 2000;

    private readonly IConversationHistoryBuilder _historyBuilder;
    private readonly IContextEngine _contextEngine;
    private readonly ISettingsService _settingsService;
    private readonly HashSet<string> _sessionsToldAboutTextProtocol = new(StringComparer.Ordinal);
    private readonly HashSet<string> _modelsWithoutThinking = new(StringComparer.OrdinalIgnoreCase);

    public LlmTurnStreamer(
        IConversationHistoryBuilder historyBuilder,
        IContextEngine contextEngine,
        ISettingsService settingsService)
    {
        _historyBuilder = historyBuilder;
        _contextEngine = contextEngine;
        _settingsService = settingsService;
    }

    /// <summary>
    /// One tool-loop model call. Emits <c>reasoning</c>, <c>delta</c> and <c>retrying</c> events, fills
    /// <paramref name="result"/> (raw content, including any text-protocol tool calls, which are filtered out of
    /// the deltas), and sets <see cref="AgentTurnState.WasCancelled"/> instead of throwing when the turn is cancelled.
    /// </summary>
    public async IAsyncEnumerable<AgentStreamEvent> StreamAsync(AgentTurnState state, LlmTurnResult result)
    {
        _historyBuilder.EnforceHardInputBudget(state.LlmMessages, state.InitialMessageCount, state.AvailableInputBudget);

        var turnContent = new StringBuilder();
        var turnReasoning = new StringBuilder();
        var toolCallFilter = new ToolCallStreamFilter();
        int? turnPromptTok = null;
        int? turnCompletionTok = null;
        int turnCacheReadTok = 0;
        int turnCacheCreationTok = 0;

        LlmApiException? modelUnavailable = null;
        Observability.ModelCallRecorder? callTrace = null;
        while (true)
        {
            // Set when the provider stayed overloaded through its retries before sending anything and the
            // provider has a fallback model: the call is made once more with that model.
            string? fallbackModel = null;
            var receivedAnything = false;
            var thinking = EffectiveThinkingLevel(state);
            var toolsForCall = state.LoopGuard.BatchWriteCircuitBroken
                ? state.PermittedTools.Where(t => !t.Name.Equals("batch_write_files", StringComparison.OrdinalIgnoreCase)).ToList()
                : state.PermittedTools;
            var completionReq = new LlmCompletionRequest(
                state.Provider,
                state.ApiKey,
                state.ModelId,
                state.LlmMessages,
                toolsForCall.Count > 0 ? toolsForCall : null,
                state.Settings.DefaultTemperature,
                state.MaxOutputTokens,
                thinking,
                LlmTimeouts.FirstByte(state.Settings, thinking));

            // One recorded model call per attempt (issue #59), including one that gave way to the fallback model.
            callTrace = state.Trace.BeginModelCall("tool_loop", state, completionReq, _contextEngine.EstimateTokens);
            var llmCallSw = Stopwatch.StartNew();
            var enumerator = state.LlmClient.StreamChatAsync(completionReq, state.LinkedCt).GetAsyncEnumerator(state.LinkedCt);
            try
            {
                while (true)
                {
                    bool moved;
                    try
                    {
                        moved = await enumerator.MoveNextAsync();
                    }
                    catch (OperationCanceledException)
                    {
                        state.WasCancelled = true;
                        break;
                    }
                    catch (Exception ex)
                    {
                        if (ex is LlmApiException { Kind: LlmErrorKind.Overloaded } &&
                            !receivedAnything && OverloadFallback.TryGetModel(state, out var fallback))
                        {
                            fallbackModel = fallback;
                            break;
                        }

                        result.Error = LlmErrorPresenter.FromException(ex, state.Provider.Id, state.ModelId);
                        if (ex is LlmApiException { Kind: LlmErrorKind.ModelUnavailable } api) modelUnavailable = api;
                        break;
                    }

                    if (!moved) break;
                    var chunk = enumerator.Current;
                    callTrace.Observe(chunk);
                    receivedAnything |= chunk.ContentDelta is { Length: > 0 } || chunk.ReasoningDelta is { Length: > 0 } ||
                        chunk.CompletedToolCall is not null;

                    if (chunk.Retry is not null)
                    {
                        yield return RetryingEvent(chunk.Retry);
                    }

                    if (chunk.Notice == LlmStreamNotice.TextToolProtocolFallback && MarkTextProtocolNoticeDue(state.Session.Id))
                    {
                        yield return new AgentStreamEvent("notice", Text: TextToolProtocolNotice);
                    }

                    if (chunk.Notice == LlmStreamNotice.ThinkingUnsupported && MarkThinkingUnsupported(state))
                    {
                        yield return new AgentStreamEvent("thinking_unsupported", Text: ThinkingUnsupportedNotice);
                    }

                    if (!string.IsNullOrEmpty(chunk.ReasoningDelta))
                    {
                        turnReasoning.Append(chunk.ReasoningDelta);
                        state.FullReasoningText.Append(chunk.ReasoningDelta);
                        yield return new AgentStreamEvent("reasoning", Text: chunk.ReasoningDelta);
                    }

                    if (!string.IsNullOrEmpty(chunk.ContentDelta))
                    {
                        bool isRoundStart = turnContent.Length == 0;
                        turnContent.Append(chunk.ContentDelta);
                        var cleanChunk = AgentText.StripPlanMarkers(toolCallFilter.Append(chunk.ContentDelta));
                        if (cleanChunk.Length > 0)
                        {
                            if (isRoundStart && state.FullAssistantText.Length > 0 && state.FullAssistantText[^1] != '\n' && cleanChunk[0] != '\n')
                            {
                                cleanChunk = "\n\n" + cleanChunk;
                            }
                            yield return state.AppendDelta(cleanChunk);
                        }
                        if (TryTrimStreamingRepetition(turnContent, out var repeatedLen))
                        {
                            // Cut the repeated spam tail from the UI and stop the stuck local model immediately.
                            var cutCount = Math.Min(repeatedLen * 3, state.FullAssistantText.Length);
                            if (cutCount > 0)
                            {
                                state.FullAssistantText.Length -= cutCount;
                                yield return new AgentStreamEvent("text_replace", Text: state.FullAssistantText.ToString());
                            }
                            state.StoppedByLoopGuard = true;
                            state.StopReason = TurnStopReasons.NoProgress;
                            yield return state.AppendDelta("\n\n> 🛑 **Tekrar döngüsü algılandı:** Model aynı ifadeyi tekrarlamaya başladığı için akış güvenli şekilde durduruldu.");
                            break;
                        }
                    }

                    if (chunk.CompletedToolCall is not null)
                    {
                        result.ToolCalls.Add(chunk.CompletedToolCall);
                    }

                    if (chunk.PromptTokens.HasValue && chunk.PromptTokens.Value > 0)
                    {
                        turnPromptTok = chunk.PromptTokens.Value;
                    }
                    if (chunk.CompletionTokens.HasValue && chunk.CompletionTokens.Value > 0)
                    {
                        turnCompletionTok = chunk.CompletionTokens.Value;
                    }
                    if (chunk.CacheReadTokens is > 0)
                    {
                        turnCacheReadTok = chunk.CacheReadTokens.Value;
                    }
                    if (chunk.CacheCreationTokens is > 0)
                    {
                        turnCacheCreationTok = chunk.CacheCreationTokens.Value;
                    }
                }
            }
            finally
            {
                llmCallSw.Stop();
                state.TotalLlmMs += llmCallSw.ElapsedMilliseconds;
                await enumerator.DisposeAsync();
            }

            if (fallbackModel is null) break;

            callTrace.CompleteSwitchedToFallback(fallbackModel);
            yield return new AgentStreamEvent("notice", Text: OverloadFallback.Notice(state.ModelId, fallbackModel));
            state.ModelId = fallbackModel;
            state.UsedOverloadFallback = true;
        }

        if (modelUnavailable is not null)
        {
            await MarkModelUnavailableAsync(state, modelUnavailable);
        }

        var heldText = AgentText.StripPlanMarkers(toolCallFilter.Flush());
        if (heldText.Length > 0)
        {
            yield return state.AppendDelta(heldText);
        }

        result.Content = turnContent.ToString();
        int requestTokens = turnPromptTok ?? _historyBuilder.EstimateMessagesTokens(state.LlmMessages);
        int completionTokens = turnCompletionTok ?? _contextEngine.EstimateTokens(
            turnReasoning.ToString() + result.Content +
            string.Join("", result.ToolCalls.Select(t => t.ArgumentsJson)));
        state.ContextUsedTokens = requestTokens;
        state.TotalPromptTokens += requestTokens;
        state.TotalCompletionTokens += completionTokens;
        state.TotalCacheReadTokens += turnCacheReadTok;
        state.TotalCacheCreationTokens += turnCacheCreationTok;
        callTrace?.Complete(
            requestTokens, completionTokens, turnCacheReadTok, turnCacheCreationTok, turnPromptTok,
            result.ToolCalls.Count, result.Error, state.WasCancelled);
    }

    /// <summary>
    /// Remembers a 404 "model not available" on the stored provider so Model Studio can show it and the next
    /// turn can use the default model. Best effort: a storage failure never hides the error itself.
    /// </summary>
    private async Task MarkModelUnavailableAsync(AgentTurnState state, LlmApiException error)
    {
        try
        {
            var stored = await _settingsService.GetProviderAsync(state.Provider.Id, CancellationToken.None);
            if (stored is not null && ModelAvailability.MarkUnavailable(stored, state.ModelId, error.ProviderMessage))
            {
                await _settingsService.SaveProviderAsync(stored, null, CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Ignored: the turn already reports the error.
        }
    }

    /// <summary>The level the user picked, or off once this model has rejected the thinking parameter.</summary>
    private Domain.Enums.ThinkingLevel EffectiveThinkingLevel(AgentTurnState state)
    {
        if (state.ThinkingLevel == Domain.Enums.ThinkingLevel.Off) return Domain.Enums.ThinkingLevel.Off;
        lock (_modelsWithoutThinking)
        {
            return _modelsWithoutThinking.Contains(ThinkingKey(state)) ? Domain.Enums.ThinkingLevel.Off : state.ThinkingLevel;
        }
    }

    /// <summary>Remembers (for this process) that the model rejects thinking; true the first time.</summary>
    private bool MarkThinkingUnsupported(AgentTurnState state)
    {
        lock (_modelsWithoutThinking)
        {
            if (_modelsWithoutThinking.Count >= MaxTrackedSessions)
            {
                _modelsWithoutThinking.Clear();
            }
            return _modelsWithoutThinking.Add(ThinkingKey(state));
        }
    }

    private static string ThinkingKey(AgentTurnState state) => state.Provider.Id + "\n" + state.ModelId;

    /// <summary>
    /// A tool-less follow-up call (delivery summary, wrap-up) whose text goes straight to the answer. It is
    /// best effort and never throws: a provider error ends it with the text received so far, and a cancelled
    /// turn sets <see cref="AgentTurnState.WasCancelled"/>.
    /// </summary>
    public async IAsyncEnumerable<AgentStreamEvent> StreamFollowUpAsync(AgentTurnState state, int maxTokens)
    {
        var request = new LlmCompletionRequest(
            state.Provider, state.ApiKey, state.ModelId, state.LlmMessages, Tools: null, 0.2, maxTokens,
            FirstByteTimeout: LlmTimeouts.FirstByte(state.Settings, Domain.Enums.ThinkingLevel.Off));

        var toolCallFilter = new ToolCallStreamFilter();
        var callTrace = state.Trace.BeginModelCall("follow_up", state, request, _contextEngine.EstimateTokens);
        bool callFailed = false;
        var enumerator = state.LlmClient.StreamChatAsync(request, state.LinkedCt).GetAsyncEnumerator(state.LinkedCt);
        try
        {
            while (true)
            {
                bool moved;
                try
                {
                    moved = await enumerator.MoveNextAsync();
                }
                catch (OperationCanceledException)
                {
                    state.WasCancelled = true;
                    break;
                }
                catch (Exception)
                {
                    // The turn's work is done; a failed closing call must not turn it into an error.
                    callFailed = true;
                    break;
                }

                if (!moved) break;
                var chunk = enumerator.Current;
                callTrace.Observe(chunk);

                if (chunk.Retry is not null)
                {
                    yield return RetryingEvent(chunk.Retry);
                }

                if (!string.IsNullOrEmpty(chunk.ContentDelta))
                {
                    var visible = toolCallFilter.Append(chunk.ContentDelta);
                    if (visible.Length > 0)
                    {
                        yield return state.AppendDelta(visible);
                    }
                }
            }
        }
        finally
        {
            callTrace.CompleteUnmeasured(state.WasCancelled, callFailed);
            await enumerator.DisposeAsync();
        }

        var heldText = toolCallFilter.Flush();
        if (heldText.Length > 0)
        {
            yield return state.AppendDelta(heldText);
        }
    }

    /// <summary>True the first time a session falls back to the text tool protocol; the notice is shown once per session.</summary>
    private bool MarkTextProtocolNoticeDue(string sessionId)
    {
        lock (_sessionsToldAboutTextProtocol)
        {
            if (_sessionsToldAboutTextProtocol.Count >= MaxTrackedSessions)
            {
                _sessionsToldAboutTextProtocol.Clear();
            }
            return _sessionsToldAboutTextProtocol.Add(sessionId);
        }
    }

    private static AgentStreamEvent RetryingEvent(LlmRetryNotice notice) => new(
        "retrying",
        Retry: new AgentRetryInfo(notice.Attempt, notice.MaxAttempts, notice.DelaySeconds, notice.Kind.ToString()));

    /// <summary>
    /// Closes a turn that was stopped early. A mode that can write files gets a short status from the model and
    /// the budget note. A read-only turn (see <see cref="TurnClosingText"/>) gets its answer instead: the model
    /// is asked once, without tools, to write the plan or answer from what it gathered.
    /// </summary>
    public async IAsyncEnumerable<AgentStreamEvent> StreamBudgetWrapUpAsync(AgentTurnState state)
    {
        bool stoppedEarly = state.BudgetExhausted || state.StoppedByLoopGuard;
        if (stoppedEarly && state.IsReadOnlyMode)
        {
            // The loop guard already wrote its own notice; a spent budget is announced before the answer so
            // that the answer (which Plan mode saves as the plan file) stays free of notices.
            if (!state.StoppedByLoopGuard)
            {
                yield return state.AppendDelta(
                    (state.FullAssistantText.Length > 0 ? "\n\n" : string.Empty) + TurnClosingText.ReadOnlyBudgetNotice(state));
            }
            yield return state.AppendDelta("\n\n");

            state.LlmMessages.Add(new LlmChatMessage("user", TurnClosingText.ReadOnlyClosingPrompt(state)));
            state.ClosingAnswerStart = state.FullAssistantText.Length;
            await foreach (var evt in StreamFollowUpAsync(state, state.MaxOutputTokens))
            {
                yield return evt;
            }
        }
        else if (state.BudgetExhausted && !state.StoppedByLoopGuard)
        {
            state.LlmMessages.Add(new LlmChatMessage(
                "user",
                "MAXIMUM SAFETY ROUND CEILING REACHED: Stop calling tools. Summarize concisely in 2-3 sentences what was completed and what remains."));

            await foreach (var evt in StreamFollowUpAsync(state, 768))
            {
                yield return evt;
            }

            yield return state.AppendDelta(TurnClosingText.BudgetNotice(state));
        }
    }

    private static bool TryTrimStreamingRepetition(StringBuilder sb, out int unitLen)
    {
        unitLen = 0;
        if (sb.Length < 260) return false;
        int windowLen = Math.Min(sb.Length, 900);
        string tail = sb.ToString(sb.Length - windowLen, windowLen);
        int maxUnit = Math.Min(200, tail.Length / 4);
        for (int len = 45; len <= maxUnit; len++)
        {
            var unit = tail.AsSpan(tail.Length - len, len);
            if (unit.IsWhiteSpace()) continue;
            // Require multi-word sentence/line punctuation so synthetic test padding ("the quick brown fox...") never triggers.
            if (unit.Count(' ') < 4 || !unit.ContainsAny('.', '\n')) continue;
            bool match = true;
            for (int rep = 1; rep <= 3; rep++)
            {
                if (!tail.AsSpan(tail.Length - len * (rep + 1), len).SequenceEqual(unit))
                {
                    match = false;
                    break;
                }
            }
            if (match)
            {
                unitLen = len;
                return true;
            }
        }
        return false;
    }
}
