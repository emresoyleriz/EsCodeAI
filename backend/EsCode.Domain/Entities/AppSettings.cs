using EsCode.Domain.Enums;

namespace EsCode.Domain.Entities;

public sealed class AppSettings
{
    public string ActiveWorkspacePath { get; set; } = string.Empty;
    /// <summary>Last opened workspace (see <see cref="Workspace"/>); null until one is opened.</summary>
    public string? ActiveWorkspaceId { get; set; }
    public string DefaultProviderId { get; set; } = "local-lmstudio";
    public string DefaultModelId { get; set; } = "google/gemma-4-12b-qat";
    public string DefaultModeId { get; set; } = "agent";
    public string Theme { get; set; } = "dark"; // dark | light
    public string WindowLayout { get; set; } = "editor"; // editor | agent
    public string ConversationDensity { get; set; } = "detailed"; // detailed | compact
    public bool ShowStatusBar { get; set; } = true;
    public string ReviewControlLocation { get; set; } = "breadcrumb";
    public bool AutoHideEditorWhenEmpty { get; set; }
    public bool AllowAgentFileWrite { get; set; } = true;
    public bool AllowAgentTerminal { get; set; } = true;
    public string TerminalApprovalPolicy { get; set; } = "ask"; // "ask" | "auto_build" | "auto_all"
    public bool RequireApprovalForMutatingCommands { get; set; } = true;

    /// <summary>
    /// Permission mode new chat sessions start in (issue #55; see <see cref="PermissionModes"/>). Settings stored before
    /// it existed read as "ask"; <see cref="TerminalApprovalPolicy"/> keeps its meaning for terminal commands in the
    /// "ask" and "accept_edits" modes, so nothing changes for an existing user until they pick another mode.
    /// </summary>
    public string DefaultPermissionMode { get; set; } = PermissionModes.Ask;

    /// <summary>Provider of the model that judges actions in Auto mode; null or empty uses the default provider.</summary>
    public string? PermissionEvaluatorProviderId { get; set; }

    /// <summary>
    /// Model that judges actions in Auto mode (a small, cheap one is enough). Null or empty: no evaluator, so every
    /// action that only policy asked about is still asked (fail closed).
    /// </summary>
    public string? PermissionEvaluatorModelId { get; set; }

    /// <summary>Longest wait for the evaluator's answer (1-30 s, default 10); a timeout asks the user.</summary>
    public int PermissionEvaluatorTimeoutSeconds { get; set; } = 10;
    public List<string> CommandAllowlist { get; set; } = new();
    public bool ApplyChangesImmediatelyWithCheckpoint { get; set; } = true;
    /// <summary>
    /// Take a restore point of the workspace before each agent turn ("Buraya geri dön"). On by default; can be
    /// turned off for very large or cloud-synced (OneDrive) folders where even the first snapshot takes long.
    /// </summary>
    public bool TurnCheckpointsEnabled { get; set; } = true;
    /// <summary>
    /// Initial model round budget of a turn (effective range 18-40). Modes that can write files extend it by 25
    /// rounds at a time while the turn makes progress, up to <see cref="MaxModelRoundsPerTurn"/>; read-only
    /// modes (Plan, Ask, read-only custom modes) never extend it.
    /// </summary>
    public int MaxToolIterations { get; set; } = 10;

    /// <summary>Hard cap on model round-trips in one turn, whatever progress is made (1-500, default 120).</summary>
    public int MaxModelRoundsPerTurn { get; set; } = 120;

    /// <summary>Hard cap on tool calls the model may run in one turn (1-5000, default 300).</summary>
    public int MaxToolCallsPerTurn { get; set; } = 300;

    /// <summary>
    /// A turn stops when the same tool call (name + normalised arguments) is seen this many times with no file
    /// change in between; this also catches A/B/A/B alternation (2-20, default 3).
    /// </summary>
    public int MaxRepeatedToolCalls { get; set; } = 3;

    /// <summary>A turn stops after this many tool rounds in a row that produced nothing new (2-50, default 5).</summary>
    public int MaxNoProgressRounds { get; set; } = 5;

    /// <summary>A turn stops after this many tool calls were denied by the mode or the user (1-100, default 8).</summary>
    public int MaxDeniedToolCalls { get; set; } = 8;

    /// <summary>
    /// An agent edit that removes more lines than this from an existing file is not applied on its own but asked
    /// about first (issue #52; 1-100000, default 30).
    /// </summary>
    public int LargeDeletionLineThreshold { get; set; } = 30;

    /// <summary>
    /// An agent edit that removes more than this share (percent) of an existing file's lines is asked about first
    /// (issue #52; 1-100, default 40). Applies from 5 removed lines up, so small fixes in tiny files stay quiet.
    /// </summary>
    public int LargeDeletionPercentThreshold { get; set; } = 40;

    /// <summary>
    /// "Ajanın DELETE/DROP gibi yıkıcı veritabanı komutları çalıştırmasına izin ver". Off by default: such commands
    /// (DELETE, DROP, TRUNCATE, ALTER, dropdb, Mongo delete*/drop*, Redis DEL/FLUSH*, migration drop/reset/rollback …)
    /// are refused outright. On: they are always asked about (never run automatically), whatever the terminal policy.
    /// </summary>
    public bool AllowDestructiveSql { get; set; }

    /// <summary>Parallel sub-agents of a Multitask turn, and background jobs running at the same time (more wait in a queue).</summary>
    public int MaxParallelSubAgents { get; set; } = 3;

    /// <summary>A background job's question (terminal, MCP, web host) is rejected when unanswered this long (10-3600 s, default 300).</summary>
    public int BackgroundJobApprovalTimeoutSeconds { get; set; } = 300;

    /// <summary>Wall-clock limit of one background job (1-480 minutes, default 30).</summary>
    public int BackgroundJobMaxMinutes { get; set; } = 30;

    /// <summary>Token budget (prompt + completion) of one background job (10 000-10 000 000, default 500 000).</summary>
    public int BackgroundJobTokenBudget { get; set; } = 500_000;
    public int AgentTimeoutSeconds { get; set; } = 180;

    /// <summary>
    /// Longest wait for a model provider to start answering a chat request (15-600 s, default 120). Turns with
    /// a thinking level wait longer (see LlmTimeouts in the application layer), since the model thinks first.
    /// </summary>
    public int LlmFirstByteTimeoutSeconds { get; set; } = 120;
    public double DefaultTemperature { get; set; } = 0.2;
    public int DefaultMaxTokens { get; set; } = 8192;

    /// <summary>Summarise the oldest chat messages with the model when the context fills up, instead of only trimming them.</summary>
    public bool AutoCompactEnabled { get; set; } = true;

    /// <summary>Share of the model's input budget (percent) above which a turn summarises older messages first.</summary>
    public int CompactionThresholdPercent { get; set; } = 80;

    /// <summary>Provider of the model that writes summaries; null or empty uses the session's provider.</summary>
    public string? CompactionProviderId { get; set; }

    /// <summary>Model that writes summaries; null or empty uses the session's model.</summary>
    public string? CompactionModelId { get; set; }
    /// <summary>
    /// Inline (ghost text) completion in the editor. Off by default: when on, the text around the cursor of the
    /// file being edited is sent to the completion model on every typing pause.
    /// </summary>
    public bool InlineCompletionEnabled { get; set; }

    /// <summary>Provider of the completion model; null or empty uses the default chat provider.</summary>
    public string? InlineCompletionProviderId { get; set; }

    /// <summary>Completion model (a small, fast one is recommended); null or empty uses the default chat model.</summary>
    public string? InlineCompletionModelId { get; set; }

    /// <summary>Typing pause before a completion is requested, in milliseconds (100-2000, default 300).</summary>
    public int InlineCompletionDebounceMs { get; set; } = 300;
    /// <summary>
    /// Exact hosts (e.g. <c>docs.python.org</c>; no parent-domain or wildcard matching) the user allowed
    /// <c>web_fetch</c> to read without asking ("always"). Every other host is asked about first.
    /// </summary>
    public List<string> WebFetchAllowedDomains { get; set; } = new();
    /// <summary>Days a turn trace (model and tool calls, context breakdown) is kept on this computer (1-365, default 30).</summary>
    public int TraceRetentionDays { get; set; } = 30;

    /// <summary>Most disk space turn traces may take, in MB (5-1000, default 50); the oldest are removed first.</summary>
    public int TraceMaxStorageMb { get; set; } = 50;

    /// <summary>
    /// Off by default. When on, the full text of every model request (prompt, history, tool results) is stored with the
    /// turn trace for debugging. It stays on this computer and is never part of a session export.
    /// </summary>
    public bool TraceStoreFullRequests { get; set; }
    public List<string> CommandDenylist { get; set; } = new()
    {
        "format ", "shutdown", "del /s /q c:\\", "rm -rf /", "diskpart"
    };
    public List<string> IgnoredDirectories { get; set; } = new()
    {
        ".git", "node_modules", "bin", "obj", ".vs", "dist", ".escode"
    };
}
