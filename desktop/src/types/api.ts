import type { TodoItem } from './todos';
import type { InlineCompletionSettingsFields } from './completion';
import type { HookRunInfo } from './hooks';
import type { SkillOrigin } from './customize';
import type { WebFetchSettingsFields } from './webSearch';
import type { UpdatesBridge } from './desktopUpdates';
import type { ExportBridge, TraceSettingsFields } from './traces';
import type { PermissionSessionFields, PermissionSettingsFields } from './permissions';
import type { SessionManagementFields } from './sessions';
import type { ErrorModelRef, LlmTimeoutSettingsFields, ModelStatusFields, ProviderOptionFields } from './modelStudio';

export interface LlmModelInfo extends ModelStatusFields {
  id: string;
  displayName: string;
  providerId: string;
  contextWindow: number;
  maxOutputTokens: number;
  defaultTemperature: number;
  supportsTools: boolean;
  supportsStreaming: boolean;
  supportsVision: boolean;
  /** USD per million tokens; null / missing = price unknown. */
  inputPricePerMTok?: number | null;
  outputPricePerMTok?: number | null;
  cachedInputPricePerMTok?: number | null;
  cacheWriteInputPricePerMTok?: number | null;
}

export interface ProviderViewDto extends ProviderOptionFields {
  id: string;
  name: string;
  kind: number; // 0 = OpenAiCompatible, 1 = Anthropic, 2 = LcwGpt
  baseUrl: string;
  hasApiKey: boolean;
  maskedApiKey: string;
  isLocal: boolean;
  isEnabled: boolean;
  defaultModel: string;
  models: LlmModelInfo[];
}

export interface ModeProfile {
  id: string;
  name: string;
  description: string;
  modeType: number;
  permissions: number;
  systemPrompt: string;
  preferredProviderId?: string | null;
  preferredModelId?: string | null;
  isBuiltIn: boolean;
  shortcut: string;
}

/** One project folder of a workspace. Files inside it are addressed as `name:relative/path`. */
export interface WorkspaceRoot {
  id: string;
  name: string;
  path: string;
}

/** A set of project folders opened together. */
export interface Workspace {
  id: string;
  name: string;
  roots: WorkspaceRoot[];
  createdAtUtc: string;
  updatedAtUtc: string;
}

export interface AppSettings
  extends
    InlineCompletionSettingsFields,
    WebFetchSettingsFields,
    LlmTimeoutSettingsFields,
    TraceSettingsFields,
    PermissionSettingsFields {
  activeWorkspacePath: string;
  activeWorkspaceId?: string | null;
  defaultProviderId: string;
  defaultModelId: string;
  defaultModeId: string;
  theme: 'dark' | 'light';
  windowLayout: 'editor' | 'agent';
  conversationDensity: 'detailed' | 'compact';
  showStatusBar: boolean;
  reviewControlLocation: string;
  autoHideEditorWhenEmpty: boolean;
  allowAgentFileWrite: boolean;
  allowAgentTerminal: boolean;
  terminalApprovalPolicy: 'ask' | 'auto_build' | 'auto_all';
  requireApprovalForMutatingCommands: boolean;
  commandAllowlist: string[];
  applyChangesImmediatelyWithCheckpoint: boolean;
  /** Restore point before each agent turn; missing (older backend) means on. */
  turnCheckpointsEnabled?: boolean;
  /** Initial model round budget of a turn (effective 18-40); read-only modes never extend it. */
  maxToolIterations: number;
  /** Hard cap on model round-trips in one turn (1-500, default 120). */
  maxModelRoundsPerTurn: number;
  /** Hard cap on tool calls in one turn (1-5000, default 300). */
  maxToolCallsPerTurn: number;
  /** Same tool call (name + normalised arguments) seen this many times stops the turn (2-20, default 3). */
  maxRepeatedToolCalls: number;
  /** Tool rounds in a row without anything new that stop the turn (2-50, default 5). */
  maxNoProgressRounds: number;
  /** Denied tool calls in one turn that stop it (1-100, default 8). */
  maxDeniedToolCalls: number;
  maxParallelSubAgents: number;
  agentTimeoutSeconds: number;
  defaultTemperature: number;
  defaultMaxTokens: number;
  /** Summarise the oldest chat messages with the model when the context fills up. */
  autoCompactEnabled: boolean;
  /** Percent of the model's input budget above which a turn summarises first. */
  compactionThresholdPercent: number;
  /** Model that writes summaries; empty / null = the session's own model. */
  compactionProviderId?: string | null;
  compactionModelId?: string | null;
  commandDenylist: string[];
  ignoredDirectories: string[];
}

export interface WorkspaceNode {
  /** Set on the top node of each workspace root when the tree was requested by workspace id. */
  rootId?: string | null;
  rootPath?: string | null;
  name: string;
  relativePath: string;
  isDirectory: boolean;
  sizeBytes: number;
  gitStatus?: string | null;
  hasPendingDiff: boolean;
  children: WorkspaceNode[];
}

export interface CodeSearchHit {
  /** Set when the search was requested by workspace id. */
  rootId?: string | null;
  rootName?: string | null;
  relativePath: string;
  lineNumber: number;
  linePreview: string;
}

export interface GitChangedFile {
  relativePath: string;
  indexStatus: string;
  workTreeStatus: string;
  isStaged: boolean;
  displayStatus: string;
}

export interface GitCommitSummary {
  hash: string;
  author: string;
  relativeDate: string;
  message: string;
}

export interface GitStatusSummary {
  isGitRepo: boolean;
  currentBranch: string;
  ahead: number;
  behind: number;
  changes: GitChangedFile[];
  branches: string[];
  recentCommits: GitCommitSummary[];
}

/** Git state of one workspace root (`GET /git/status-all`). `isRepo: false` means the folder is not a repository. */
export interface GitRootStatus {
  rootId: string;
  rootName: string;
  rootPath: string;
  isRepo: boolean;
  branch: string;
  ahead: number;
  behind: number;
  changes: GitChangedFile[];
  branches: string[];
  recentCommits: GitCommitSummary[];
  remoteUrl: string;
}

export interface PendingDiffChange {
  id: string;
  sessionId?: string | null;
  /** Absolute path of the workspace root the file belongs to. */
  workspacePath: string;
  workspaceId?: string | null;
  rootId?: string | null;
  rootName?: string | null;
  relativePath: string;
  isNewFile: boolean;
  originalContent: string;
  proposedContent: string;
  originalSha256: string;
  proposedSha256: string;
  unifiedDiff: string;
  addedLines: number;
  removedLines: number;
  status: number; // 0=Pending, 1=Accepted, 2=Rejected, 3=Conflict
  createdAtUtc: string;
}

export interface ToolExecutionRecord {
  callId: string;
  toolName: string;
  argumentsJson: string;
  resultContent: string;
  allowed: boolean;
  success: boolean;
  durationMs: number;
  /** Structured result for a card (JSON), e.g. the graph of `code_graph`. The model never reads it. */
  displayJson?: string | null;
}

export interface ChatMessage {
  id: string;
  sessionId: string;
  /** `summary` replaces the older messages flagged `isCompacted` in what the model receives. */
  role: 'user' | 'assistant' | 'system' | 'tool' | 'summary';
  content: string;
  reasoningContent?: string | null;
  modeId: string;
  modelId?: string | null;
  toolCalls: ToolExecutionRecord[];
  contextReferences: string[];
  promptTokens: number;
  completionTokens: number;
  /** Part of `promptTokens` that was read from the provider's prompt cache. */
  cacheReadTokens?: number;
  /** Part of `promptTokens` that was written to the provider's prompt cache. */
  cacheCreationTokens?: number;
  /** Estimate from list prices; null / missing when the model has no known price. */
  estimatedCostUsd?: number | null;
  durationSeconds?: number;
  createdAtUtc: string;
  createdDiffs?: PendingDiffChange[];
  /** Covered by a summary: still shown, no longer sent to the model. */
  isCompacted?: boolean;
  /** On a summary: how many conversation messages it replaced. */
  compactedMessageCount?: number;
  compactedFiles?: string[];
  /** On a summary: when it was made (`createdAtUtc` only places it in the conversation). */
  compactedAtUtc?: string | null;
  /** Input tokens of the last model request of the turn, and the budget they are measured against. */
  contextUsedTokens?: number | null;
  contextLimitTokens?: number | null;
  /** User message that invoked a slash command: what the model received (`content` is what was typed). */
  expandedContent?: string | null;
  /** Assistant message: the to-do list at the end of a turn that changed it. */
  todos?: TodoItem[] | null;
}

/** Outcome of a compaction: payload of the `compaction` SSE event and of `POST /chat/sessions/{id}/compact`. */
export interface ChatCompactionResult {
  status: 'Compacted' | 'NothingToCompact' | 'Failed' | 'SessionNotFound' | 'Busy';
  summary?: ChatMessage | null;
  compactedMessageIds?: string[] | null;
  message?: string | null;
  contextUsedTokens?: number | null;
  contextLimitTokens?: number | null;
}

export interface ChatSession extends PermissionSessionFields, SessionManagementFields {
  id: string;
  title: string;
  workspacePath: string;
  workspaceId?: string | null;
  activeModeId: string;
  providerId?: string | null;
  modelId?: string | null;
  createdAtUtc: string;
  updatedAtUtc: string;
  messages: ChatMessage[];
}

export interface AgentJob {
  id: string;
  parentJobId?: string | null;
  sessionId?: string | null;
  name: string;
  role: string;
  taskPrompt: string;
  modeId: string;
  modelId: string;
  status: number; // 0=Pending, 1=Running, 2=Waiting, 3=Paused, 4=Completed, 5=Failed, 6=Cancelled
  resultSummary: string;
  logs: string[];
  modifiedFiles: string[];
  totalTokens: number;
  startedAtUtc: string;
  completedAtUtc?: string | null;
}

export interface CustomRule {
  id: string;
  name: string;
  scope: string;
  globPattern?: string | null;
  content: string;
  isEnabled: boolean;
}

export interface AgentSkill extends SkillOrigin {
  id: string;
  slashCommand: string;
  name: string;
  description: string;
  instructionsMarkdown: string;
  isEnabled: boolean;
}

export type { McpServerConfig } from './mcp';

export interface AuditLogEntry {
  id: string;
  category: string;
  action: string;
  modeId: string;
  allowed: boolean;
  details: string;
  timestampUtc: string;
}

export interface TerminalCommandResult {
  exitCode: number;
  stdOut: string;
  stdErr: string;
  durationMs: number;
  timedOut: boolean;
}

export interface PendingTerminalApproval {
  approvalId: string;
  /**
   * terminal: a command line; mcp: an MCP tool call (command = tool and arguments, workingDirectory = server);
   * web: a web_fetch (command = the full URL with its query string, workingDirectory = the domain).
   */
  command: string;
  workingDirectory: string;
  reason: string;
  kind?: 'terminal' | 'mcp' | 'web' | 'edit' | 'delete';
}

export type AgentErrorKind =
  | 'RateLimit'
  | 'Overloaded'
  | 'Auth'
  | 'ContextTooLarge'
  | 'BadRequest'
  | 'Network'
  | 'ModelUnavailable'
  | 'NoResponse'
  | 'Unknown';

/** Payload of the `error` event: `userMessage` is short and safe to show; `detail` is the raw provider text. */
export interface AgentErrorInfo extends ErrorModelRef {
  kind: AgentErrorKind;
  userMessage: string;
  detail: string;
}

/** Payload of the `retrying` event: the backend is waiting `delaySeconds` before attempt `attempt`. */
export interface AgentRetryInfo {
  attempt: number;
  maxAttempts: number;
  delaySeconds: number;
  kind: AgentErrorKind;
}

export interface AgentStreamEvent {
  type:
    | 'session'
    | 'reasoning'
    | 'delta'
    | 'tool_start'
    | 'tool_result'
    | 'diff_created'
    | 'terminal_approval'
    | 'subagent'
    | 'usage'
    | 'retrying'
    | 'notice'
    | 'thinking_unsupported'
    | 'compaction_start'
    | 'compaction'
    | 'compaction_failed'
    | 'checkpoint'
    | 'checkpoint_wait'
    | 'text_replace'
    | 'todos'
    | 'hook'
    | 'error'
    | 'done';
  text?: string;
  tool?: ToolExecutionRecord;
  diff?: PendingDiffChange;
  approval?: PendingTerminalApproval;
  subAgent?: AgentJob;
  promptTokens?: number;
  completionTokens?: number;
  cacheReadTokens?: number | null;
  cacheCreationTokens?: number | null;
  estimatedCostUsd?: number | null;
  messageId?: string;
  error?: AgentErrorInfo;
  retry?: AgentRetryInfo;
  compaction?: ChatCompactionResult;
  contextUsedTokens?: number | null;
  contextLimitTokens?: number | null;
  /** `done`: why the backend stopped the turn early; absent or null when the model finished on its own. */
  stopReason?: TurnStopReason | null;
  /** `todos`: the agent's whole to-do list after an accepted update. */
  todos?: TodoItem[] | null;
  /** `hook`: one finished run of a user-defined hook. */
  hook?: HookRunInfo | null;
}

/** Reasons the backend reports in `done.stopReason` (see TurnStopReasons in the backend). */
export type TurnStopReason =
  | 'round_limit'
  | 'tool_call_limit'
  | 'repeated_tool_call'
  | 'repeated_failure'
  | 'tool_failures'
  | 'denied_tools'
  | 'file_oscillation'
  | 'no_progress'
  | 'plan_not_executed'
  | 'empty_response';

/** A shell session started by the Electron main process. `id` is an opaque random handle. */
export interface PtySessionInfo {
  id: string;
  shell: string;
  cwd: string;
}

/**
 * Preload bridge to the interactive terminal (PTY sessions in the Electron main process).
 * Only the human user's terminal panel uses it; the agent's `run_terminal` tool never does.
 */
export interface PtyBridge {
  isAvailable: () => Promise<{ available: boolean; reason?: string }>;
  /** `cwd` must be an open workspace folder (or below one); the main process rejects anything else. */
  create: (options: { cwd: string; cols: number; rows: number }) => Promise<PtySessionInfo>;
  kill: (id: string) => Promise<boolean>;
  write: (id: string, data: string) => void;
  resize: (id: string, cols: number, rows: number) => void;
  /** Confirms that `chars` of output were rendered (flow control). */
  ack: (id: string, chars: number) => void;
  onData: (listener: (id: string, data: string) => void) => () => void;
  onExit: (listener: (id: string, info: { exitCode: number; signal: number }) => void) => () => void;
}

declare global {
  interface Window {
    escodeDesktop?: {
      isElectron: boolean;
      openDirectoryDialog: () => Promise<string | null>;
      getBackendUrl: () => Promise<string>;
      /** Per-launch API session token, held by the Electron main process. */
      getApiToken?: () => Promise<string>;
      /** Absent in a plain browser and in older preload scripts. */
      pty?: PtyBridge;
      /** Application updates (packaged builds); absent in a plain browser. */
      updates?: UpdatesBridge;
      /** Saving a session export (save dialog in the main process); absent in a plain browser. */
      exportFiles?: ExportBridge;
    };
  }
}

/** One project rule file (AGENTS.md, CLAUDE.md, .cursorrules, .escode/rules/*.md) found in a workspace root. */
export interface ProjectRuleFile {
  rootLabel: string;
  relativePath: string;
  tokens: number;
  truncated: boolean;
  omitted: boolean;
}

export interface ProjectRulesInfo {
  files: ProjectRuleFile[];
  truncated: boolean;
  maxTotalTokens: number;
}
