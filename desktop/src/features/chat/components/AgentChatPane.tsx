import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useLayoutStore } from '../../../app/layoutStore';
import { StartBackgroundJobDialog } from '../../agents/components/StartBackgroundJobDialog';
import { useAgentsStore } from '../../agents/store';
import { useEditorStore } from '../../editor/store';
import { useWorkspaceStore } from '../../explorer/store';
import { useSettingsStore } from '../../settings/store';
import { mergePromptInsert } from '../composerText';
import { selectPermissionPickerValue } from '../permissionModeActions';
import { pickerValueFor } from '../permissionModes';
import { useChatStore } from '../store';
import { buildCommandList } from '../slashCommands/registry';
import { runActionCommand } from '../slashCommands/runAction';
import { useSlashCommandsStore } from '../slashCommands/store';
import { thinkingModelKey } from '../thinking';
import { currentTodos } from '../todos';
import { ChangesDockTray } from './ChangesDockTray';
import { ChatComposer } from './ChatComposer';
import { ChatHistoryDrawer } from './ChatHistoryDrawer';
import { ChatTopBar } from './ChatTopBar';
import { MessageList } from './MessageList';
import { TodoListPanel } from './TodoListPanel';
import { ChatTabStrip } from '../tabs/ChatTabStrip';
import { useTabDraft } from '../hooks/useTabDraft';

/** Right-hand agent chat pane: header, history, message stream, pending changes and the composer. */
export const AgentChatPane: React.FC = () => {
  const width = useLayoutStore((s) => s.chatWidth);
  const externalPromptInsert = useChatStore((s) => s.externalPromptInsert);
  const isStreaming = useChatStore((s) => s.isStreaming);
  const selectedModeId = useChatStore((s) => s.selectedModeId);
  const permissionMode = useChatStore((s) => s.permissionMode);
  const providers = useSettingsStore((s) => s.providers);
  const modes = useSettingsStore((s) => s.modes);
  const selectedProviderId = useSettingsStore((s) => s.selectedProviderId);
  const selectedModelId = useSettingsStore((s) => s.selectedModelId);
  const thinkingLevel = useChatStore((s) => s.thinkingLevel);
  const thinkingUnsupported = useChatStore((s) =>
    s.thinkingUnsupportedModels.includes(thinkingModelKey(selectedProviderId, selectedModelId))
  );
  const activeFilePath = useEditorStore((s) => s.activeFilePath);
  const skills = useAgentsStore((s) => s.skills);
  const promptCommands = useSlashCommandsStore((s) => s.promptCommands);
  const commands = useMemo(() => buildCommandList(promptCommands, skills), [promptCommands, skills]);
  const workspacePath = useWorkspaceStore((s) => s.workspacePath);
  const workspaceId = useWorkspaceStore((s) => s.workspaceId);
  const roots = useWorkspaceStore((s) => s.roots);
  const rootCount = roots.length;
  const liveTodos = useChatStore((s) => s.liveTodos);
  const storedTodos = useChatStore((s) => currentTodos(s.activeSession?.messages));
  const todos = liveTodos ?? storedTodos;

  const [prompt, setPrompt] = useState('');
  const showHistoryDrawer = useChatStore((s) => s.showHistory);
  const activeTabId = useChatStore((s) => s.activeTabId);
  const [showPlusMenu, setShowPlusMenu] = useState(false);
  const [backgroundPrompt, setBackgroundPrompt] = useState<string | null>(null);
  const searchInputRef = useRef<HTMLInputElement>(null);

  // Several roots: the commands of every root of the stored workspace; otherwise the open folder's.
  const reloadCommands = useCallback(() => {
    void useSlashCommandsStore
      .getState()
      .load(rootCount > 1 ? { workspaceId } : { workspacePath: workspacePath || null });
  }, [rootCount, workspaceId, workspacePath]);

  useEffect(() => {
    reloadCommands();
  }, [reloadCommands]);

  // Each tab keeps its own unsent text; declared before the insert effect so a fork's prompt lands in the new tab.
  useTabDraft(activeTabId, prompt, setPrompt);

  useEffect(() => {
    if (!externalPromptInsert) return;
    setPrompt((prev) => mergePromptInsert(prev, externalPromptInsert));
    useChatStore.getState().clearExternalPromptInsert();
  }, [externalPromptInsert]);

  return (
    <div className="chat-pane" style={{ width }}>
      <ChatTopBar searchInputRef={searchInputRef} />
      <ChatTabStrip />

      {showHistoryDrawer && (
        <ChatHistoryDrawer
          onClose={() => useChatStore.getState().setShowHistory(false)}
          searchInputRef={searchInputRef}
        />
      )}

      <MessageList setPrompt={setPrompt} onBackgroundClick={() => showPlusMenu && setShowPlusMenu(false)} />

      <ChangesDockTray />

      {!isStreaming && todos && todos.length > 0 && <TodoListPanel items={todos} />}

      <ChatComposer
        prompt={prompt}
        onPromptChange={(next) => {
          // Command files are re-read when the menu opens, so a new .escode/commands file shows up at once.
          if (next === '/') reloadCommands();
          setPrompt(next);
        }}
        showMenu={showPlusMenu}
        onShowMenuChange={setShowPlusMenu}
        activeFilePath={activeFilePath}
        skills={skills}
        commands={commands}
        onRunAction={(name, args) => runActionCommand(name, args, () => setPrompt('/'))}
        onSend={(text, attachedFiles) => useChatStore.getState().sendMessage(text, attachedFiles)}
        providers={providers}
        selectedProviderId={selectedProviderId}
        selectedModelId={selectedModelId}
        onSelectModel={(pid, mid) => useSettingsStore.getState().selectProviderAndModel(pid, mid)}
        modes={modes}
        selectedModeId={selectedModeId}
        onSelectMode={(modeId) => useChatStore.getState().setSelectedModeId(modeId)}
        permissionValue={pickerValueFor(selectedModeId, permissionMode)}
        onSelectPermission={selectPermissionPickerValue}
        thinkingLevel={thinkingLevel}
        onSelectThinking={(level) => useChatStore.getState().setThinkingLevel(level)}
        thinkingUnsupported={thinkingUnsupported}
        onOpenModelStudio={() => useLayoutStore.getState().openSettings('models')}
        isStreaming={isStreaming}
        onStop={() => useChatStore.getState().stopStream()}
        onRunInBackground={workspaceId ? () => setBackgroundPrompt(prompt) : undefined}
      />

      {backgroundPrompt !== null && (
        <StartBackgroundJobDialog
          initialPrompt={backgroundPrompt}
          workspaceId={workspaceId}
          roots={roots}
          modeId={selectedModeId}
          permissionMode={permissionMode}
          providerId={selectedProviderId}
          modelId={selectedModelId}
          onClose={(started) => {
            setBackgroundPrompt(null);
            if (started) {
              setPrompt('');
              useLayoutStore.setState({ sidebarTab: 'agents', showSidebar: true });
            }
          }}
        />
      )}
    </div>
  );
};
