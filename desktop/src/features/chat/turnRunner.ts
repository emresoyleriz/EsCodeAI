import { apiClient } from '../../services/apiClient';
import { useLayoutStore } from '../../app/layoutStore';
import { errorMessage, isAbortError } from '../../shared/helpers/errors';
import { showToast } from '../../shared/stores/toastStore';
import type { AgentStreamEvent } from '../../types/api';
import { useAgentsStore } from '../agents/store';
import { useEditorStore } from '../editor/store';
import { useWorkspaceStore } from '../explorer/store';
import { useSettingsStore } from '../settings/store';
import { useAgentTerminalStore } from '../terminal/agentTerminalStore';
import { AGENT_TAB_ID, usePtyTabsStore } from '../terminal/ptyStore';
import { applyCompaction } from './compaction';
import { planPathFromTool } from './messages';
import { createStreamTextBatcher } from './streamBatcher';
import { beginStream, reduceStreamEvent, resolveActiveSession, toErrorInfo } from './streamReducer';
import { patchTab, readTab, type ChatGet, type ChatSet } from './tabs/tabAccess';
import type { TurnArgs } from './tabs/tabState';
import { belongsTo, blockingTab, claimRoots, releaseRoots, turnRoots, workspaceKey } from './tabs/workspaceGate';
import { effectiveThinkingLevel, thinkingModelKey } from './thinking';

export const OTHER_WORKSPACE_MESSAGE =
  'Bu sekmedeki sohbet başka bir çalışma alanına ait. Yeni bir sekmede devam edin ya da o çalışma alanını açın.';

/** Controllers of the turns that are streaming, by tab (not serialisable, so kept outside the store). */
const controllers = new Map<string, AbortController>();

/** Stops the tab's running turn, if any. */
export function abortTab(tabId: string): void {
  controllers.get(tabId)?.abort();
}

/** Starts the waiting turns whose folders are free again (another tab's turn on them has ended). */
export function startWaitingTurns(set: ChatSet, get: ChatGet): void {
  const roots = turnRoots(useWorkspaceStore.getState());
  for (const tabId of get().tabOrder) {
    const tab = readTab(get(), tabId);
    if (!tab?.waitingTurn || tab.isStreaming || blockingTab(tabId, roots)) continue;
    const args = tab.waitingTurn;
    patchTab(set, tabId, { waitingTurn: null });
    void runTurn(set, get, tabId, args);
  }
}

/**
 * Runs one agent turn in a tab and routes its stream events to that tab, shown or not. A turn whose folders are
 * in use by another tab's turn waits instead (see workspaceGate) and starts when that one ends.
 */
export async function runTurn(set: ChatSet, get: ChatGet, tabId: string, args: TurnArgs): Promise<void> {
  const [userPrompt, attachedFiles, overrideModeId, planToExecute, approvedPlanPath] = args;
  const tab = readTab(get(), tabId);
  if (!tab || tab.isStreaming) return;

  const workspace = useWorkspaceStore.getState();
  const workspacePath = workspace.workspacePath;
  const currentKey = workspaceKey(workspace);
  if (!belongsTo(tab.workspaceKey, workspace)) {
    showToast(OTHER_WORKSPACE_MESSAGE);
    return;
  }
  const roots = turnRoots(workspace);
  if (blockingTab(tabId, roots)) {
    patchTab(set, tabId, { waitingTurn: args });
    return;
  }
  claimRoots(tabId, roots);

  const modeToUse = overrideModeId || tab.selectedModeId;
  const sessionId = tab.activeSession?.id || '';
  const { selectedProviderId, selectedModelId } = useSettingsStore.getState();
  const { activeFilePath, openFiles, selectedCode } = useEditorStore.getState();
  const activeOpenFile = activeFilePath ? openFiles.find((f) => f.relativePath === activeFilePath) : undefined;
  const modelKey = thinkingModelKey(selectedProviderId, selectedModelId);
  const thinkingLevel = effectiveThinkingLevel(get().thinkingLevel, get().thinkingUnsupportedModels, modelKey);

  patchTab(set, tabId, (s) => ({
    ...beginStream(s, sessionId),
    isStreaming: true,
    waitingTurn: null,
    workspaceKey: s.workspaceKey || currentKey,
    lastTurn: args
  }));

  const controller = new AbortController();
  controllers.set(tabId, controller);

  const apply = (evt: AgentStreamEvent) => patchTab(set, tabId, (s) => reduceStreamEvent(s, evt));
  const batcher = createStreamTextBatcher(apply);

  const onEvent = (evt: AgentStreamEvent) => {
    if (evt.type === 'reasoning' || evt.type === 'delta') {
      if (evt.text) batcher.push(evt);
      return;
    }
    if (
      evt.type === 'tool_start' ||
      evt.type === 'tool_result' ||
      evt.type === 'terminal_approval' ||
      evt.type === 'text_replace'
    ) {
      batcher.flush();
    }
    if ((evt.type === 'tool_start' || evt.type === 'tool_result') && evt.tool) {
      // Mirrored into the read-only "Agent" terminal tab; the agent still runs through the backend tool.
      useAgentTerminalStore.getState().record(evt.tool);
      if (evt.type === 'tool_start' && evt.tool.toolName === 'run_terminal') {
        useLayoutStore.getState().showDockTab('terminal');
        usePtyTabsStore.getState().setActiveTab(AGENT_TAB_ID);
      } else if (evt.type === 'tool_result' && evt.tool.toolName === 'save_plan' && evt.tool.success) {
        const planPath = planPathFromTool(evt.tool);
        if (planPath) void useEditorStore.getState().openFile(planPath);
      }
    }
    apply(evt);

    if (evt.type === 'session' && evt.text) {
      const id = evt.text;
      patchTab(set, tabId, (s) => ({
        activeSession: resolveActiveSession(s.activeSession, id, {
          userPrompt,
          workspacePath,
          modeId: modeToUse,
          providerId: selectedProviderId,
          modelId: selectedModelId,
          nowIso: new Date().toISOString()
        })
      }));
    } else if (evt.type === 'diff_created' && evt.diff) {
      // Refresh workspace state without navigating the editor. The user can open a change
      // explicitly from the change list or the Review action.
      if (workspacePath && useWorkspaceStore.getState().workspacePath === workspacePath) {
        void workspace.refresh(workspacePath);
      }
    } else if (evt.type === 'subagent' && evt.subAgent) {
      useAgentsStore.getState().upsertJob(evt.subAgent);
    } else if (evt.type === 'compaction' && evt.compaction) {
      // Older messages stay on screen (flagged); the summary appears between them and the recent ones.
      const result = evt.compaction;
      patchTab(set, tabId, (s) => ({
        activeSession: s.activeSession
          ? { ...s.activeSession, messages: applyCompaction(s.activeSession.messages, result) }
          : s.activeSession
      }));
    } else if (evt.type === 'compaction_failed' && evt.text) {
      showToast(evt.text);
    } else if (evt.type === 'notice' && evt.text) {
      // One-off information from the backend (e.g. the model fell back to the text tool protocol).
      showToast(evt.text);
    } else if (evt.type === 'thinking_unsupported') {
      // The model rejected the thinking parameter: the backend already answered without it. Remember the
      // model so the selector is shown disabled and later turns do not send the parameter again.
      set((s) => ({
        thinkingUnsupportedModels: s.thinkingUnsupportedModels.includes(modelKey)
          ? s.thinkingUnsupportedModels
          : [...s.thinkingUnsupportedModels, modelKey]
      }));
      if (evt.text) showToast(evt.text);
    }
    // `error` events are rendered as a card in the chat (see StreamErrorCard), never as a raw toast.
  };

  let wasAborted = false;
  try {
    await apiClient.streamChatTurn(
      {
        sessionId,
        userPrompt,
        modeId: modeToUse,
        providerId: selectedProviderId,
        modelId: selectedModelId,
        workspacePath,
        // Several roots: the turn runs against the whole workspace and file paths are rootName:path addresses.
        workspaceId: workspace.roots.length > 1 ? workspace.workspaceId : null,
        activeFilePath,
        activeFileContent: activeOpenFile?.content ?? null,
        selectedCode: selectedCode || null,
        attachedFiles,
        planToExecute,
        approvedPlanPath,
        thinkingLevel,
        permissionMode: tab.permissionMode
      },
      onEvent,
      controller.signal
    );
  } catch (err: unknown) {
    if (isAbortError(err)) {
      wasAborted = true;
    } else {
      patchTab(set, tabId, {
        streamError: {
          ...toErrorInfo(errorMessage(err), 'Network'),
          userMessage: 'EsCode arka ucuyla bağlantı kesildi. Tekrar deneyebilirsiniz.'
        }
      });
    }
  } finally {
    batcher.flush();
    const snapshot = readTab(get(), tabId);
    const hasPartial = Boolean(
      snapshot &&
        (snapshot.streamingText.trim() ||
          snapshot.streamingReasoning.trim() ||
          snapshot.streamingTools.length > 0 ||
          snapshot.streamingDiffs.length > 0)
    );

    patchTab(set, tabId, (s) => {
      let nextSession = s.activeSession;
      if (wasAborted && hasPartial) {
        const base = nextSession ?? {
          id: s.resolvedSessionId || `aborted-${Date.now()}`,
          title: userPrompt.slice(0, 48),
          workspacePath,
          activeModeId: modeToUse,
          providerId: selectedProviderId,
          modelId: selectedModelId,
          createdAtUtc: new Date().toISOString(),
          updatedAtUtc: new Date().toISOString(),
          messages: []
        };
        const lastMsg = base.messages[base.messages.length - 1];
        const msgs = [...base.messages];
        if (!lastMsg || lastMsg.role !== 'user' || lastMsg.content !== userPrompt) {
          msgs.push({
            id: `aborted-user-${Date.now()}`,
            sessionId: base.id,
            role: 'user',
            content: userPrompt,
            contextReferences: attachedFiles,
            toolCalls: [],
            promptTokens: 0,
            completionTokens: 0,
            modeId: modeToUse,
            modelId: selectedModelId,
            createdAtUtc: new Date().toISOString()
          });
        }
        const contentWithNote = `${s.streamingText.trimEnd()}${s.streamingText.trim() ? '\n\n' : ''}*(Durduruldu)*`;
        msgs.push({
          id: `partial-assistant-${Date.now()}`,
          sessionId: base.id,
          role: 'assistant',
          content: contentWithNote,
          reasoningContent: s.streamingReasoning || null,
          contextReferences: [],
          toolCalls: s.streamingTools,
          createdDiffs: s.streamingDiffs,
          todos: s.liveTodos ?? undefined,
          promptTokens: s.turnUsage?.promptTokens ?? 0,
          completionTokens: s.turnUsage?.completionTokens ?? 0,
          modeId: modeToUse,
          modelId: selectedModelId,
          createdAtUtc: new Date().toISOString()
        });
        nextSession = { ...base, messages: msgs };
      }
      return {
        activeSession: nextSession,
        isStreaming: false,
        pendingTerminalApprovals: [],
        retryStatus: null,
        waitStatus: null,
        isCompacting: false
      };
    });

    controllers.delete(tabId);
    releaseRoots(tabId);
    startWaitingTurns(set, get);
    const resolvedSessionId = readTab(get(), tabId)?.resolvedSessionId;
    if (resolvedSessionId) {
      try {
        if (wasAborted) await new Promise((r) => setTimeout(r, 180));
        const fullSession = await apiClient.getChatSession(resolvedSessionId);
        const currentMessages = readTab(get(), tabId)?.activeSession?.messages ?? [];
        const localLast = currentMessages[currentMessages.length - 1];
        const remoteLast = fullSession.messages[fullSession.messages.length - 1];
        const remoteIsOlder =
          wasAborted &&
          (fullSession.messages.length < currentMessages.length ||
            (localLast?.role === 'assistant' &&
              remoteLast?.role === 'assistant' &&
              (remoteLast.content?.length ?? 0) <
                (localLast.content?.replace('*(Durduruldu)*', '').trim().length ?? 0)));
        if (!remoteIsOlder) {
          patchTab(set, tabId, { activeSession: fullSession, turnUsage: null });
        }
        set({ sessions: await workspace.listChatSessions() });
      } catch {
        // session reload is best-effort; the streamed/committed turn stays on screen
      }
    }
    if (workspacePath && useWorkspaceStore.getState().workspacePath === workspacePath) {
      await workspace.refresh(workspacePath);
    }
    // The shown tab's queue is drained by useQueueDrain; a tab in the background drains its own here.
    if (get().activeTabId !== tabId) get().drainQueue(tabId);
  }
}
