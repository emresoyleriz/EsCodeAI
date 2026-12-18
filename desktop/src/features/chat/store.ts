import { create } from 'zustand';
import { useLayoutStore } from '../../app/layoutStore';
import { apiClient } from '../../services/apiClient';
import { errorMessage } from '../../shared/helpers/errors';
import { showToast } from '../../shared/stores/toastStore';
import type { ChatSession } from '../../types/api';
import { isPlanPath, toForwardSlashes } from '../editor/language';
import { useEditorStore } from '../editor/store';
import { useWorkspaceStore } from '../explorer/store';
import { useSettingsStore } from '../settings/store';
import { initialStreamState, type ChatStreamState } from './streamReducer';
import { readThinkingLevel, writeThinkingLevel } from './thinking';
import { defaultPermissionMode, normalizePermissionMode } from './permissionModes';
import type { PermissionMode } from '../../types/permissions';
import type { TerminalApprovalDecision, ThinkingLevel } from './types';
import { createSessionActions } from './sessionActions';
import { patchTab, readTab, tabWithSession } from './tabs/tabAccess';
import { createTabActions } from './tabs/tabActions';
import { FIRST_TAB_ID, freshTab, type QueuedPrompt, type TabState } from './tabs/tabState';
import { workspaceKey } from './tabs/workspaceGate';
import { abortTab, runTurn } from './turnRunner';

/**
 * The chat store. Its tab fields ({@link TabState}) are those of the tab on screen, so the components read them
 * as before; the other open tabs live in `tabSnapshots` and their turns keep streaming there (issue #60).
 */
export interface ChatState extends ChatStreamState, TabState {
  sessions: ChatSession[];
  externalPromptInsert: string;
  /** Open chat tabs, in strip order. */
  tabOrder: string[];
  activeTabId: string;
  /** Every open tab except the shown one. */
  tabSnapshots: Record<string, TabState>;
  /** Whether the history drawer is open (also toggled by its keyboard shortcut). */
  showHistory: boolean;
  /** Thinking / reasoning level sent with every turn (remembered across restarts). */
  thinkingLevel: ThinkingLevel;
  /** `provider::model` keys the backend reported as rejecting the thinking parameter (until restart). */
  thinkingUnsupportedModels: string[];

  setThinkingLevel: (level: ThinkingLevel) => void;
  setSelectedModeId: (modeId: string) => void;
  /** Changes the permission mode; an open session stores it right away. */
  setPermissionMode: (mode: PermissionMode) => void;
  /** Reveals the chat pane and hands a snippet / @reference / slash command to the composer. */
  insertIntoPrompt: (text: string) => void;
  clearExternalPromptInsert: () => void;
  setShowHistory: (open: boolean | ((prev: boolean) => boolean)) => void;
  /** Opens a session: shows its tab when one is open, otherwise loads it into the shown tab (a new one while that streams). */
  selectSession: (id: string) => Promise<void>;
  /** Empties the shown tab for a new chat (a new tab when the shown one is busy). */
  newSession: () => void;
  /** Opens a new, empty tab and shows it; returns its id. */
  openTab: () => string;
  activateTab: (id: string) => void;
  /** Closes a tab; its running turn, if any, is stopped. The last tab is replaced by an empty one. */
  closeTab: (id: string) => void;
  /** Shows the next (1) or previous (-1) tab, wrapping around. */
  cycleTab: (step: 1 | -1) => void;
  /** Shows an empty tab for a new chat: the shown one if it is empty, an empty one, or a new one. */
  newChatTab: () => string;
  /** Drops the shown tab's turn that waits for another tab's turn on the same folders. */
  cancelWaitingTurn: () => void;
  /** After another workspace was opened: its session list, one empty tab, and the tabs still running. */
  resetForWorkspace: (sessions: ChatSession[]) => void;
  /** Renames a session (issue #60); false when it failed or the title was empty. */
  renameSession: (id: string, title: string) => Promise<boolean>;
  togglePinned: (id: string) => Promise<void>;
  /** Opens a new tab with a fork of the shown chat that starts at the given user message (issue #60). */
  forkFromMessage: (messageId: string) => Promise<void>;
  deleteSession: (id: string) => Promise<void>;
  deleteAllSessions: () => Promise<void>;
  /** Sends a prompt, or queues it when a turn is already streaming. */
  sendMessage: (
    prompt: string,
    attachedFiles: string[],
    overrideModeId?: string,
    planToExecute?: string,
    approvedPlanPath?: string
  ) => void;
  executeTurn: (
    userPrompt: string,
    attachedFiles: string[],
    overrideModeId?: string,
    planToExecute?: string,
    approvedPlanPath?: string
  ) => Promise<void>;
  /** Re-sends the user message of the turn that failed. No-op while streaming or when nothing was sent. */
  retryLastTurn: () => void;
  dismissStreamError: () => void;
  /** Starts the tab's next queued prompt (the shown tab by default); false when the queue is empty or a turn runs. */
  drainQueue: (tabId?: string) => boolean;
  /** Drops one message that waits in the shown tab's queue. */
  removeQueuedPrompt: (id: string) => void;
  clearQueuedPrompts: () => void;
  stopStream: () => void;
  /** Asks the backend to summarise the oldest messages of the open session now. No-op while a turn is running. */
  compactSession: () => Promise<void>;
  resolveTerminalApproval: (approvalId: string, decision: TerminalApprovalDecision) => Promise<void>;
  buildPlan: (relativePath: string) => Promise<void>;
}

let queueSeq = 0;
const nextQueueId = () => `q-${Date.now()}-${++queueSeq}`;

export const useChatStore = create<ChatState>((set, get) => ({
  ...initialStreamState,
  ...freshTab('agent', 'ask'),
  sessions: [],
  externalPromptInsert: '',
  thinkingLevel: readThinkingLevel(),
  thinkingUnsupportedModels: [],
  tabOrder: [FIRST_TAB_ID],
  activeTabId: FIRST_TAB_ID,
  tabSnapshots: {},
  showHistory: false,
  ...createTabActions(set, get),
  ...createSessionActions(set, get),

  setThinkingLevel: (thinkingLevel) => {
    writeThinkingLevel(thinkingLevel);
    set({ thinkingLevel });
  },
  setSelectedModeId: (selectedModeId) => set({ selectedModeId }),
  setPermissionMode: (permissionMode) => {
    set({ permissionMode });
    const id = get().activeSession?.id;
    if (id) void apiClient.setSessionPermissionMode(id, permissionMode).catch(() => undefined);
  },
  insertIntoPrompt: (text) => {
    useLayoutStore.getState().setShowChatPane(true);
    set({ externalPromptInsert: text });
  },
  clearExternalPromptInsert: () => set({ externalPromptInsert: '' }),
  setShowHistory: (open) => set((s) => ({ showHistory: typeof open === 'function' ? open(s.showHistory) : open })),

  selectSession: async (id) => {
    const open = tabWithSession(get(), id);
    if (open && open !== get().activeTabId) get().activateTab(open);
    // A tab that is streaming keeps its chat; the session then opens in a new tab.
    if (open && get().isStreaming) return;
    if (!open && (get().isStreaming || get().waitingTurn)) get().openTab();
    const tabId = get().activeTabId;
    const full = await apiClient.getChatSession(id);
    patchTab(set, tabId, {
      activeSession: full,
      selectedModeId: full.activeModeId || 'agent',
      permissionMode: normalizePermissionMode(full.permissionMode ?? defaultPermissionMode()),
      workspaceKey: workspaceKey(useWorkspaceStore.getState()),
      streamError: null,
      stopReason: null,
      contextUsage: null,
      liveTodos: null
    });
  },
  newSession: () => {
    if (get().isStreaming || get().waitingTurn) {
      get().openTab();
      return;
    }
    set({
      activeSession: null,
      permissionMode: defaultPermissionMode(),
      workspaceKey: '',
      streamError: null,
      stopReason: null,
      contextUsage: null,
      liveTodos: null
    });
  },
  deleteSession: async (id) => {
    await apiClient.deleteChatSession(id);
    const list = await useWorkspaceStore.getState().listChatSessions();
    set({ sessions: list });
    // Other tabs that showed the deleted chat close (unless a turn still runs in them).
    for (const tabId of [...get().tabOrder]) {
      const tab = readTab(get(), tabId);
      if (tabId !== get().activeTabId && tab?.activeSession?.id === id && !tab.isStreaming) get().closeTab(tabId);
    }
    if (get().activeSession?.id === id && !get().isStreaming) {
      const next = list.find((s) => !tabWithSession(get(), s.id));
      set({ activeSession: next ? await apiClient.getChatSession(next.id) : null });
    }
  },
  deleteAllSessions: async () => {
    await Promise.all(get().sessions.map((s) => apiClient.deleteChatSession(s.id)));
    get().resetForWorkspace([]);
    showToast('Tüm sohbet geçmişi silindi');
  },

  sendMessage: (prompt, attachedFiles, overrideModeId, planToExecute, approvedPlanPath) => {
    if (get().isStreaming || get().waitingTurn) {
      // Plan execution turns are never queued behind another turn; everything else keeps its attachments.
      const queued: QueuedPrompt = { id: nextQueueId(), prompt, attachedFiles: [...attachedFiles], overrideModeId };
      set((s) => ({ queuedPrompts: [...s.queuedPrompts, queued] }));
      return;
    }
    void get().executeTurn(prompt, attachedFiles, overrideModeId, planToExecute, approvedPlanPath);
  },

  retryLastTurn: () => {
    const { isStreaming, lastTurn } = get();
    if (isStreaming || !lastTurn) return;
    void get().executeTurn(...lastTurn);
  },
  dismissStreamError: () => set({ streamError: null }),

  drainQueue: (tabId = get().activeTabId) => {
    const tab = readTab(get(), tabId);
    if (!tab || tab.isStreaming || tab.waitingTurn || tab.queuedPrompts.length === 0) return false;
    const [next, ...rest] = tab.queuedPrompts;
    patchTab(set, tabId, { queuedPrompts: rest });
    void runTurn(set, get, tabId, [next.prompt, next.attachedFiles, next.overrideModeId]);
    return true;
  },

  executeTurn: (userPrompt, attachedFiles, overrideModeId, planToExecute, approvedPlanPath) =>
    runTurn(set, get, get().activeTabId, [userPrompt, attachedFiles, overrideModeId, planToExecute, approvedPlanPath]),

  removeQueuedPrompt: (id) => set((s) => ({ queuedPrompts: s.queuedPrompts.filter((q) => q.id !== id) })),
  clearQueuedPrompts: () => set({ queuedPrompts: [] }),

  stopStream: () => abortTab(get().activeTabId),

  compactSession: async () => {
    const { activeSession, isStreaming, isCompacting, activeTabId: tabId } = get();
    if (!activeSession || isStreaming || isCompacting) return;
    set({ isCompacting: true });
    try {
      const result = await apiClient.compactChatSession(activeSession.id);
      if (result.status !== 'Compacted') {
        showToast(result.message || 'Sohbet özetlenemedi.');
        return;
      }
      const reloaded = await apiClient.getChatSession(activeSession.id);
      if (readTab(get(), tabId)?.activeSession?.id !== activeSession.id) return;
      patchTab(set, tabId, {
        activeSession: reloaded,
        contextUsage:
          result.contextUsedTokens && result.contextLimitTokens
            ? { usedTokens: result.contextUsedTokens, limitTokens: result.contextLimitTokens }
            : null
      });
      showToast(`Önceki ${result.summary?.compactedMessageCount ?? 0} mesaj özetlendi.`);
    } catch (err: unknown) {
      showToast(errorMessage(err));
    } finally {
      patchTab(set, tabId, { isCompacting: false });
    }
  },

  resolveTerminalApproval: async (approvalId, decision) => {
    const kind = get().pendingTerminalApprovals.find((a) => a.approvalId === approvalId)?.kind;
    try {
      await apiClient.resolveTerminalApproval(approvalId, decision);
      set((s) => ({
        pendingTerminalApprovals: s.pendingTerminalApprovals.filter((a) => a.approvalId !== approvalId)
      }));
      if (decision === 'allow_always') {
        await useSettingsStore.getState().reloadSettings();
        if (kind === 'web')
          showToast('Ana makine her zaman izinli web adreslerine eklendi (Ayarlar > Agents & Security).');
        else showToast('Terminal onay politikası "Her Zaman İzin Ver" olarak güncellendi.');
      }
    } catch (err: unknown) {
      showToast(errorMessage(err));
    }
  },

  buildPlan: async (relativePath) => {
    const normalizedPath = toForwardSlashes(relativePath);
    if (!isPlanPath(normalizedPath)) {
      showToast('Yalnızca plans/ içindeki Markdown planları build edilebilir.');
      return;
    }

    const editor = useEditorStore.getState();
    const selectedPlan = editor.openFiles.find((file) => toForwardSlashes(file.relativePath) === normalizedPath);
    if (selectedPlan && selectedPlan.content !== selectedPlan.savedContent) {
      await editor.saveFile(selectedPlan.relativePath);
    }

    set({ selectedModeId: 'agent' });
    void get().executeTurn(
      `Planı onayladım (${normalizedPath}). Yeniden plan oluşturmadan ve tekrar onay istemeden doğrudan proje kaynak kod dosyalarını oluşturarak tüm görevleri eksiksiz tamamla.`,
      [],
      'agent',
      undefined,
      normalizedPath
    );
  }
}));
