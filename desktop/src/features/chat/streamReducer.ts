import type {
  AgentErrorInfo,
  AgentRetryInfo,
  AgentStreamEvent,
  ChatSession,
  PendingDiffChange,
  PendingTerminalApproval,
  ToolExecutionRecord
} from '../../types/api';
import type { HookRunInfo } from '../../types/hooks';
import type { TodoItem } from '../../types/todos';

/** Token usage and estimated cost the backend reported for the turn that is running or just ended. */
export interface TurnUsage {
  promptTokens: number;
  completionTokens: number;
  cacheReadTokens: number;
  cacheCreationTokens: number;
  /** null when the model has no known price. */
  estimatedCostUsd: number | null;
}

function addUsage(prev: TurnUsage | null, evt: AgentStreamEvent): TurnUsage {
  const cost = evt.estimatedCostUsd ?? null;
  const prevCost = prev?.estimatedCostUsd ?? null;
  return {
    promptTokens: (prev?.promptTokens ?? 0) + (evt.promptTokens ?? 0),
    completionTokens: (prev?.completionTokens ?? 0) + (evt.completionTokens ?? 0),
    cacheReadTokens: (prev?.cacheReadTokens ?? 0) + (evt.cacheReadTokens ?? 0),
    cacheCreationTokens: (prev?.cacheCreationTokens ?? 0) + (evt.cacheCreationTokens ?? 0),
    estimatedCostUsd: cost === null && prevCost === null ? null : (cost ?? 0) + (prevCost ?? 0)
  };
}

/** How full the model's context was on the latest request. */
export interface ContextUsage {
  usedTokens: number;
  limitTokens: number;
}

/** UI state derived from the SSE events of one agent turn. */
export interface ChatStreamState {
  /** Session id the backend assigned to (or confirmed for) the running turn; '' until known. */
  resolvedSessionId: string;
  streamingReasoning: string;
  streamingText: string;
  streamingTools: ToolExecutionRecord[];
  streamingDiffs: PendingDiffChange[];
  pendingTerminalApprovals: PendingTerminalApproval[];
  /** Prompt + completion tokens accumulated over the app session (not reset per turn). */
  sessionTokenTotal: number;
  /** Usage of the current turn until the saved session (which then contains it) is reloaded. */
  turnUsage: TurnUsage | null;
  /** Set by the `error` event (or a transport failure); rendered as a card in the chat, not as raw text. */
  streamError: AgentErrorInfo | null;
  /** Set while the backend waits before re-sending a failed model request; cleared by the next event. */
  retryStatus: AgentRetryInfo | null;
  /** Set while tools wait for a slow restore point (large / OneDrive folders); cleared by the next event. */
  waitStatus: string | null;
  /** True while the backend summarises older messages (before a turn, or on the manual action). */
  isCompacting: boolean;
  /** Reported by the latest `usage` event or manual compaction; null until then (stored messages are used instead). */
  contextUsage: ContextUsage | null;
  streamDone: boolean;
  /** Why the backend stopped the last turn early (from `done`); null when it ended on its own. */
  stopReason: string | null;
  /** The agent's to-do list from the latest `todos` event of this turn; null until one arrives (the stored one shows). */
  liveTodos: TodoItem[] | null;
  /** Hooks that ran in this turn, one line each in the chat (`hook` events). */
  hookRuns: HookRunInfo[];
}

export const initialStreamState: ChatStreamState = {
  resolvedSessionId: '',
  streamingReasoning: '',
  streamingText: '',
  streamingTools: [],
  streamingDiffs: [],
  pendingTerminalApprovals: [],
  sessionTokenTotal: 0,
  turnUsage: null,
  streamError: null,
  retryStatus: null,
  waitStatus: null,
  isCompacting: false,
  contextUsage: null,
  streamDone: false,
  stopReason: null,
  liveTodos: null,
  hookRuns: []
};

/** Resets the per-turn fields before a new turn starts; the token total carries over. */
export function beginStream<S extends ChatStreamState>(state: S, sessionId: string): S {
  return {
    ...state,
    resolvedSessionId: sessionId,
    streamingReasoning: '',
    streamingText: '',
    streamingTools: [],
    streamingDiffs: [],
    pendingTerminalApprovals: [],
    turnUsage: null,
    streamError: null,
    retryStatus: null,
    waitStatus: null,
    isCompacting: false,
    streamDone: false,
    stopReason: null,
    liveTodos: null,
    hookRuns: []
  };
}

function upsertBy<T>(list: T[], item: T, same: (a: T) => boolean): T[] {
  const idx = list.findIndex(same);
  if (idx < 0) return [...list, item];
  const copy = [...list];
  copy[idx] = item;
  return copy;
}

/**
 * Pure SSE event reducer: (state, event) -> next state. Events with a missing payload are ignored.
 * Tolerates out-of-order delivery: a `tool_result` without a preceding `tool_start` is appended, and a late
 * or duplicate `tool_start` never overwrites a record that is already present.
 */
export function reduceStreamEvent<S extends ChatStreamState>(state: S, evt: AgentStreamEvent): S {
  if (evt.type === 'retrying') {
    return evt.retry ? { ...state, retryStatus: evt.retry } : state;
  }
  if (evt.type === 'checkpoint_wait') {
    return evt.text ? { ...state, waitStatus: evt.text } : state;
  }
  // Any other event means the request got through (or the turn ended): the retry / wait indicators go away.
  const next = state.retryStatus || state.waitStatus ? { ...state, retryStatus: null, waitStatus: null } : state;
  return reduceTurnEvent(next, evt);
}

/** Fallback for an `error` event without a typed payload (older backend or transport-level failure). */
export function toErrorInfo(text: string, kind: AgentErrorInfo['kind'] = 'Unknown'): AgentErrorInfo {
  return { kind, userMessage: 'Model yanıtı alınırken beklenmeyen bir hata oluştu.', detail: text };
}

function reduceTurnEvent<S extends ChatStreamState>(state: S, evt: AgentStreamEvent): S {
  switch (evt.type) {
    case 'text_replace':
      // The backend took text back out of the answer (code the model pasted into the chat is written to a file).
      return { ...state, streamingText: evt.text ?? '' };
    case 'session':
      return evt.text ? { ...state, resolvedSessionId: evt.text } : state;
    case 'reasoning':
      return evt.text ? { ...state, streamingReasoning: state.streamingReasoning + evt.text } : state;
    case 'delta':
      return evt.text ? { ...state, streamingText: state.streamingText + evt.text } : state;
    case 'tool_start': {
      const tool = evt.tool;
      if (!tool || state.streamingTools.some((t) => t.callId === tool.callId)) return state;
      return { ...state, streamingTools: [...state.streamingTools, tool] };
    }
    case 'tool_result': {
      const tool = evt.tool;
      if (!tool) return state;
      return { ...state, streamingTools: upsertBy(state.streamingTools, tool, (t) => t.callId === tool.callId) };
    }
    case 'diff_created': {
      const diff = evt.diff;
      if (!diff) return state;
      return { ...state, streamingDiffs: upsertBy(state.streamingDiffs, diff, (d) => d.id === diff.id) };
    }
    case 'terminal_approval': {
      const approval = evt.approval;
      if (!approval || state.pendingTerminalApprovals.some((a) => a.approvalId === approval.approvalId)) return state;
      return { ...state, pendingTerminalApprovals: [...state.pendingTerminalApprovals, approval] };
    }
    case 'compaction_start':
      return { ...state, isCompacting: true };
    case 'compaction':
    case 'compaction_failed':
      // The store applies the summary to the open session (see applyCompaction) or shows the notice.
      return { ...state, isCompacting: false };
    case 'usage':
      return {
        ...state,
        contextUsage:
          evt.contextUsedTokens && evt.contextLimitTokens
            ? { usedTokens: evt.contextUsedTokens, limitTokens: evt.contextLimitTokens }
            : state.contextUsage,
        turnUsage: addUsage(state.turnUsage, evt),
        sessionTokenTotal: state.sessionTokenTotal + (evt.promptTokens ?? 0) + (evt.completionTokens ?? 0)
      };
    case 'error':
      if (evt.error) return { ...state, streamError: evt.error };
      return evt.text ? { ...state, streamError: toErrorInfo(evt.text) } : state;
    case 'hook':
      return evt.hook ? { ...state, hookRuns: [...state.hookRuns, evt.hook] } : state;
    case 'todos':
      return evt.todos ? { ...state, liveTodos: evt.todos } : state;
    case 'done':
      return { ...state, streamDone: true, stopReason: evt.stopReason ?? null };
    case 'subagent':
    default:
      // Sub-agent jobs live in the agents store (see upsertAgentJob); nothing to change here.
      return state;
  }
}

export interface PlaceholderSessionMeta {
  userPrompt: string;
  workspacePath: string;
  modeId: string;
  providerId: string;
  modelId: string;
  nowIso: string;
}

/**
 * Returns the active session for a `session` event: the existing one when ids match, otherwise a
 * placeholder titled after the prompt that keeps the messages already on screen.
 */
export function resolveActiveSession(
  prev: ChatSession | null,
  sessionId: string,
  meta: PlaceholderSessionMeta
): ChatSession {
  if (prev && prev.id === sessionId) return prev;
  return {
    id: sessionId,
    title: meta.userPrompt.slice(0, 44),
    workspacePath: meta.workspacePath,
    activeModeId: meta.modeId,
    providerId: meta.providerId,
    modelId: meta.modelId,
    createdAtUtc: meta.nowIso,
    updatedAtUtc: meta.nowIso,
    messages: prev?.messages ?? []
  };
}
