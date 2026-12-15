import React, { useEffect, useMemo, useState } from 'react';
import { ToolResultCards } from '../../codeGraph/components/ToolResultCards';
import { HookRunLines } from '../../hooks/components/HookRunLines';
import { useEditorStore } from '../../editor/store';
import { useChatStore } from '../store';
import { currentTodos } from '../todos';
import { DiffCard } from './DiffCard';
import { MessageContentRenderer } from './MessageContent';
import { TodoListPanel } from './TodoListPanel';
import { retryStatusText } from './retryStatusText';
import { WorkTraceCollapsible } from './WorkTrace';

/** Seconds since streaming started (at least 1), ticking once per second. */
function useLiveElapsedSeconds(): number {
  const [liveElapsedSec, setLiveElapsedSec] = useState(1);
  useEffect(() => {
    const started = Date.now();
    const timer = setInterval(() => {
      setLiveElapsedSec(Math.max(1, Math.floor((Date.now() - started) / 1000)));
    }, 1000);
    return () => clearInterval(timer);
  }, []);
  return liveElapsedSec;
}

/**
 * The assistant turn that is currently streaming: status line, work trace, text and diffs. Its pending approvals are
 * not shown here but by {@link PendingApprovalsDock} at the end of the conversation, below the streamed text.
 */
export const LiveTurn: React.FC = () => {
  const streamingTools = useChatStore((s) => s.streamingTools);
  const streamingText = useChatStore((s) => s.streamingText);
  const streamingReasoning = useChatStore((s) => s.streamingReasoning);
  const streamingDiffs = useChatStore((s) => s.streamingDiffs);
  const retryStatus = useChatStore((s) => s.retryStatus);
  const waitStatus = useChatStore((s) => s.waitStatus);
  const isCompacting = useChatStore((s) => s.isCompacting);
  const hookRuns = useChatStore((s) => s.hookRuns);
  const liveTodos = useChatStore((s) => s.liveTodos);
  const sessionMessages = useChatStore((s) => s.activeSession?.messages);
  const storedTodos = useMemo(() => currentTodos(sessionMessages), [sessionMessages]);
  const todos = liveTodos ?? storedTodos;
  const pendingDiffs = useEditorStore((s) => s.pendingDiffs);
  const editor = useEditorStore.getState();
  const openFile = (path: string) => void editor.openFile(path);
  const applyCode = editor.applyCodeBlock;
  const liveElapsedSec = useLiveElapsedSeconds();

  return (
    <div className="assistant-turn">
      {todos && todos.length > 0 && <TodoListPanel items={todos} />}
      <div style={{ display: 'inline-flex', alignItems: 'center', gap: 7, fontSize: 11.5, color: '#aeaeb2' }}>
        <span className="live-pulse-dot" />
        <span role="status" data-retrying={retryStatus ? 'true' : undefined}>
          {retryStatus
            ? retryStatusText(retryStatus)
            : waitStatus
              ? waitStatus
              : isCompacting
                ? 'Önceki mesajlar özetleniyor…'
                : streamingTools.length > 0 && !streamingText && !streamingReasoning
                  ? 'Araç çalıştırılıyor…'
                  : streamingText || streamingReasoning
                    ? 'Yanıt yazılıyor…'
                    : liveElapsedSec >= 8
                      ? 'Model yanıtı hazırlanıyor…'
                      : 'Düşünüyor…'}
        </span>
      </div>
      <WorkTraceCollapsible isLive elapsedSec={liveElapsedSec} reasoning={streamingReasoning} tools={streamingTools} />
      <ToolResultCards tools={streamingTools} />
      <HookRunLines runs={hookRuns} />

      <MessageContentRenderer
        content={streamingText}
        isLive
        knownFiles={new Set(streamingDiffs.map((d) => d.relativePath.toLowerCase()))}
        onOpenFile={openFile}
        onApplyCode={applyCode}
      />

      {streamingDiffs.length > 0 && (
        <DiffCard
          diffs={streamingDiffs}
          pendingDiffs={pendingDiffs}
          onInspectDiff={editor.inspectPendingDiff}
          onOpenFile={openFile}
          onAcceptDiff={editor.acceptDiff}
          onRejectDiff={editor.rejectDiff}
        />
      )}
    </div>
  );
};
