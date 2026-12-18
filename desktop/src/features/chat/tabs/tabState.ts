import type { ChatSession } from '../../../types/api';
import type { PermissionMode } from '../../../types/permissions';
import { initialStreamState, type ChatStreamState } from '../streamReducer';

/** A message typed while a turn was running; it is sent, with its attachments, when the tab is free again. */
export interface QueuedPrompt {
  id: string;
  prompt: string;
  attachedFiles: string[];
  overrideModeId?: string;
}

/** Arguments of one turn, so a failed or waiting turn can be started again unchanged. */
export type TurnArgs = [
  userPrompt: string,
  attachedFiles: string[],
  overrideModeId?: string,
  planToExecute?: string,
  approvedPlanPath?: string
];

/**
 * Everything that belongs to one chat tab (issue #60). The open tab's copy lives at the top level of the chat
 * store, where the components read it; the other tabs are kept in `tabSnapshots` and keep receiving their
 * stream events there, so a turn goes on running while another tab is shown.
 */
export interface TabState extends Omit<ChatStreamState, 'sessionTokenTotal'> {
  activeSession: ChatSession | null;
  selectedModeId: string;
  /** Permission mode of the tab's session, or of the next new one (issue #55). */
  permissionMode: PermissionMode;
  isStreaming: boolean;
  queuedPrompts: QueuedPrompt[];
  /** Arguments of the most recent turn, so a failed turn can be sent again unchanged. */
  lastTurn: TurnArgs | null;
  /**
   * A turn that waits because another tab is running a turn on the same workspace folders; it starts on its own
   * when that turn ends. Null when nothing waits.
   */
  waitingTurn: TurnArgs | null;
  /** Workspace folder the tab's chat belongs to; '' until the tab has run or opened a chat. */
  workspaceKey: string;
}

const STREAM_KEYS = (Object.keys(initialStreamState) as (keyof ChatStreamState)[]).filter(
  (key) => key !== 'sessionTokenTotal'
) as (keyof TabState)[];

/** Every field of {@link TabState}; used to cut a tab's copy out of the store. */
export const TAB_KEYS: readonly (keyof TabState)[] = [
  ...STREAM_KEYS,
  'activeSession',
  'selectedModeId',
  'permissionMode',
  'isStreaming',
  'queuedPrompts',
  'lastTurn',
  'waitingTurn',
  'workspaceKey'
];

/** The tab fields of `source` (the store's top level, or a merged snapshot). */
export function pickTab(source: TabState): TabState {
  const tab = {} as Record<string, unknown>;
  for (const key of TAB_KEYS) tab[key] = source[key];
  return tab as unknown as TabState;
}

/** A tab with no chat yet: a new session in the given work and permission mode. */
export function freshTab(selectedModeId: string, permissionMode: PermissionMode): TabState {
  const { sessionTokenTotal: _ignored, ...stream } = initialStreamState;
  return {
    ...stream,
    activeSession: null,
    selectedModeId,
    permissionMode,
    isStreaming: false,
    queuedPrompts: [],
    lastTurn: null,
    waitingTurn: null,
    workspaceKey: ''
  };
}

let nextTabNumber = 1;

/** A new, unique tab id. */
export function newTabId(): string {
  nextTabNumber += 1;
  return `tab-${nextTabNumber}`;
}

/** Id of the tab the store starts with. */
export const FIRST_TAB_ID = 'tab-1';
