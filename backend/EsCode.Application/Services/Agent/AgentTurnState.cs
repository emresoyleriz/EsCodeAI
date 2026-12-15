using System.Diagnostics;
using System.Text;
using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Domain.Entities;

using Pricing = EsCode.Application.Services.Pricing;

namespace EsCode.Application.Services.Agent;

/// <summary>
/// Mutable state of a single chat turn. The orchestrator creates one instance per turn and hands it
/// to the collaborators (context assembly, LLM streaming, tool loop, verification, finalisation),
/// which read and update it instead of sharing dozens of local variables.
/// </summary>
public sealed class AgentTurnState
{
    /// <summary>Default of <see cref="AppSettings.MaxModelRoundsPerTurn"/>; the turn uses <see cref="HardMaxIterations"/>.</summary>
    public const int HardMaxToolIterationsCeiling = TurnLimits.DefaultMaxModelRounds;
    public const int MaxVerificationFixCycles = 4;

    // ---- Resolved inputs (set once during initialisation) ----
    public required ChatTurnRequest Request { get; init; }
    public required AppSettings Settings { get; init; }
    /// <summary>The prompt as the model receives it: the expansion when the user invoked a slash command.</summary>
    public required string UserPromptText { get; init; }
    /// <summary>The slash command the prompt invoked, if any.</summary>
    public SlashCommandInvocation? SlashCommand { get; init; }
    /// <summary>Notices from turn setup (e.g. a command's mode request that was ignored), streamed after the session event.</summary>
    public IReadOnlyList<string> SetupNotices { get; init; } = [];
    /// <summary>Path of the first root of <see cref="OpenWorkspace"/>; empty when no folder is open.</summary>
    public required string Workspace { get; init; }
    /// <summary>The workspace the turn runs against, with all of its roots.</summary>
    public Domain.Entities.Workspace OpenWorkspace { get; init; } = new();
    public required ModeProfile Mode { get; init; }
    /// <summary>The session's permission mode for this turn (issue #55; see <see cref="Domain.Enums.PermissionModes"/>).</summary>
    public string PermissionMode { get; init; } = Domain.Enums.PermissionModes.Ask;
    public required LlmProviderConfig Provider { get; init; }
    public required string ApiKey { get; init; }
    /// <summary>Model the turn calls; switches to the provider's fallback model when the first one is overloaded.</summary>
    public required string ModelId { get; set; }

    /// <summary>True once this turn moved to the provider's fallback model (only once per turn).</summary>
    public bool UsedOverloadFallback { get; set; }
    public required int AvailableInputBudget { get; init; }
    public required int MaxOutputTokens { get; init; }
    public required ChatSession Session { get; init; }
    public Domain.Enums.ThinkingLevel ThinkingLevel { get; init; }
    public Stopwatch TurnStopwatch { get; init; } = Stopwatch.StartNew();

    // ---- Approved plan execution ----
    public string? ApprovedPlanPath { get; set; }
    public string? ApprovedPlanContent { get; set; }
    public bool IsApprovedPlanExecution { get; set; }
    public bool ApprovedPlanCreated { get; set; }
    public string? GeneratedPlanPath { get; set; }

    // ---- Prompt / context ----
    public string EnrichedContext { get; set; } = string.Empty;
    public string SystemPrompt { get; set; } = string.Empty;
    /// <summary>Length of the leading part of <see cref="SystemPrompt"/> that is identical on every turn (cacheable prefix).</summary>
    public int SystemPromptStableLength { get; set; }
    public ProjectRules ProjectRules { get; set; } = ProjectRules.Empty;
    public ChatMessage UserMessage { get; set; } = new();
    public List<LlmChatMessage> LlmMessages { get; set; } = new();
    public int InitialMessageCount { get; set; }
    public List<LlmToolDefinition> PermittedTools { get; set; } = new();

    // ---- Runtime collaborators ----
    public AgentJob MainJob { get; set; } = null!;
    public CancellationToken LinkedCt { get; set; }
    public ILlmClient LlmClient { get; set; } = null!;
    private TurnLimits? _limits;
    private ToolLoopGuard? _loopGuard;

    /// <summary>Loop limits of this turn, read from the settings the turn started with.</summary>
    public TurnLimits Limits => _limits ??= TurnLimits.FromSettings(Settings);
    public ToolLoopGuard LoopGuard => _loopGuard ??= new ToolLoopGuard(Limits);

    /// <summary>The most model rounds this turn may ever take, however productive it is.</summary>
    public int HardMaxIterations => Limits.MaxModelRounds;

    /// <summary>True when the mode cannot write files (Plan, Ask, read-only custom modes): the answer is the deliverable.</summary>
    public bool IsReadOnlyMode => !Mode.Permissions.HasFlag(Domain.Enums.ToolPermissionFlags.WriteFiles);

    // ---- Accumulated output ----
    public StringBuilder FullAssistantText { get; } = new();
    public StringBuilder FullReasoningText { get; } = new();
    public List<ToolExecutionRecord> ExecutedTools { get; } = new();
    public List<PendingDiffChange> CreatedDiffs { get; } = new();

    /// <summary>The agent's to-do list: the session's list when the turn started, then every accepted update.</summary>
    public List<TodoItem>? Todos { get; set; }
    /// <summary>True once an update_todos call changed <see cref="Todos"/> in this turn; the list is then stored with the turn.</summary>
    public bool TodosChanged { get; set; }

    // ---- Counters and telemetry ----
    public int TotalPromptTokens { get; set; }
    public int TotalCompletionTokens { get; set; }
    public int TotalCacheReadTokens { get; set; }
    public int TotalCacheCreationTokens { get; set; }
    /// <summary>Input tokens of the most recent model request of the turn (estimated until a provider reports them).</summary>
    public int ContextUsedTokens { get; set; }
    public long SetupMs { get; set; }
    public long ContextBuildMs { get; set; }
    public long TotalLlmMs { get; set; }
    public long TotalToolMs { get; set; }
    public long TotalVerifyMs { get; set; }
    public string VerificationOutcome { get; set; } = "not-run";
    public int MaxIterations { get; set; }

    // ---- Loop flags ----
    public bool RetriedMissingWriteTool { get; set; }

    /// <summary>
    /// Set by the self-correction that asks the model to write the code it pasted into the chat: the pasted code is
    /// taken out of the chat again (it goes into the file), see <see cref="Services.AgentOrchestrator"/>.
    /// </summary>
    public bool RetractLastTurnText { get; set; }
    public bool PendingUnverifiedDiffs { get; set; }
    public int VerificationFixCycles { get; set; }
    public bool LastVerificationFailed { get; set; }
    public bool BudgetExhausted { get; set; }
    public bool StoppedByLoopGuard { get; set; }
    /// <summary>Set by verification when it failed and asked the model for a repair round.</summary>
    public bool VerificationRepairRequested { get; set; }
    public bool WasCancelled { get; set; }
    /// <summary>One of <see cref="TurnStopReasons"/> once the turn was stopped early; null otherwise.</summary>
    public string? StopReason { get; set; }
    /// <summary>Tool calls requested by the model and run in this turn (internal records such as save_plan excluded).</summary>
    public int ModelToolCallCount { get; set; }
    /// <summary>
    /// Start of the answer the model wrote in the tool-less closing call of a stopped read-only turn; -1 when
    /// there was no such call. Text before it is exploration narration and stop notices.
    /// </summary>
    public int ClosingAnswerStart { get; set; } = -1;
    public int PlanNoCodeWriteAttempts { get; set; }
    public int PrematurePauseContinuations { get; set; }
    public int DiffsCountAtLastContinuation { get; set; }
    public int MissingPlanDeliverableReminders { get; set; }

    // ---- Hooks (issue #16) ----
    /// <summary>Times a Stop hook sent the turn back to the model (at most <see cref="Hooks.HookTurnStep.MaxStopContinuations"/>).</summary>
    public int StopHookContinuations { get; set; }
    /// <summary>Set by the Stop hooks when the turn goes back to the model; cleared when it is read.</summary>
    public bool StopHookContinueRequested { get; set; }
    /// <summary>True once the Stop hooks ran for the end of this turn.</summary>
    public bool StopHooksRan { get; set; }
    /// <summary>Set when a UserPromptSubmit hook blocked the prompt: the message shown to the user.</summary>
    public string? PromptBlockedByHook { get; set; }

    // ---- Observability (issue #59) ----
    /// <summary>Trace of this turn (model calls, tool calls, events); written in the background when the turn ends.</summary>
    public Observability.TurnTrace Trace { get; } = new();

    // ---- Persistence flags ----
    public bool UserMessagePersisted { get; set; }
    public bool AssistantMessagePersisted { get; set; }

    /// <summary>Estimated USD cost of the model calls counted so far; null when the model's price is unknown.</summary>
    public decimal? EstimatedCostUsd => Pricing.UsageCostCalculator.Calculate(
        Pricing.UsageCostCalculator.ResolvePricing(Provider, ModelId),
        TotalPromptTokens,
        TotalCompletionTokens,
        TotalCacheReadTokens,
        TotalCacheCreationTokens);

    /// <summary>Tool context for this turn; falls back to the single folder when no workspace was resolved.</summary>
    public ToolExecutionContext CreateToolContext()
    {
        var permissions = CreatePermissionScope();
        return OpenWorkspace.Roots.Count > 0
            ? new ToolExecutionContext(OpenWorkspace, Mode, Settings, Session.Id, UserMessage.Id, permissions)
            : new ToolExecutionContext(Domain.Entities.Workspace.SingleRoot(Workspace), Mode, Settings, Session.Id, UserMessage.Id, permissions);
    }

    /// <summary>
    /// The permission layer's view of this turn (issue #55). The user's typed message is the statement of intent; the
    /// expansion of a slash command (possibly from a workspace file), tool results and file content are untrusted data.
    /// A background job reviews its whole result before merging, so its edits are never kept without review.
    /// </summary>
    private PermissionScope CreatePermissionScope() => new(
        PermissionMode,
        Request.UserPrompt ?? UserPromptText,
        autoAcceptEdits: Request.Background is null,
        recentToolResults: () => (SlashCommand is null ? [] : new[] { "Slash command text: " + UserPromptText })
            .Concat(ExecutedTools.TakeLast(3).Where(r => !r.ContainsSecretsHint).Select(r => r.ResultContent))
            .ToList(),
        writtenFiles: () => CreatedDiffs.Select(d => d.RelativePath).ToList());

    public bool CanWriteFiles =>
        Mode.Permissions.HasFlag(Domain.Enums.ToolPermissionFlags.WriteFiles) && Settings.AllowAgentFileWrite;

    /// <summary>Raises the iteration ceiling when the current iteration is the last allowed one.</summary>
    public void ExtendIterationsIfAtLimit(int iteration, int extraIterations)
    {
        if (iteration + 1 >= MaxIterations)
        {
            MaxIterations = Math.Min(HardMaxIterations, MaxIterations + extraIterations);
        }
    }

    /// <summary>Appends text to the assistant answer and returns the matching SSE delta event.</summary>
    public AgentStreamEvent AppendDelta(string text)
    {
        FullAssistantText.Append(text);
        return new AgentStreamEvent("delta", Text: text);
    }
}
