import { beforeEach, describe, expect, it, vi } from 'vitest';
import { apiClient } from '../../../services/apiClient';
import { makeSession, makeTool } from '../../../test/factories';
import { resetStores } from '../../../test/resetStores';
import type { AgentStreamEvent } from '../../../types/api';
import type { ChatTurnPayload } from '../../../services/chatApi';
import { useWorkspaceStore } from '../../explorer/store';
import { useChatStore } from '../store';
import { anyTabStreaming, readTab } from './tabAccess';

interface OpenStream {
  payload: ChatTurnPayload;
  emit: (evt: AgentStreamEvent) => void;
  end: () => Promise<void>;
  signal?: AbortSignal;
}

/** Streams that stay open until the test ends them, so several can run at once. */
function controllableStreams(): OpenStream[] {
  const streams: OpenStream[] = [];
  vi.spyOn(apiClient, 'streamChatTurn').mockImplementation(
    (payload, onEvent, signal) =>
      new Promise<void>((resolve, reject) => {
        signal?.addEventListener('abort', () => reject(new DOMException('aborted', 'AbortError')));
        streams.push({
          payload,
          emit: onEvent,
          signal,
          end: async () => {
            resolve();
            await flush();
          }
        });
      })
  );
  return streams;
}

const flush = () => new Promise((r) => setTimeout(r, 0));

function useWorkspace(path: string) {
  useWorkspaceStore.setState({
    workspacePath: path,
    workspaceId: '',
    roots: [],
    refresh: vi.fn().mockResolvedValue(undefined),
    listChatSessions: vi.fn().mockResolvedValue([])
  });
}

const chat = () => useChatStore.getState();

beforeEach(() => {
  vi.restoreAllMocks();
  resetStores();
  useWorkspace('/ws/a');
  vi.spyOn(apiClient, 'getChatSession').mockImplementation(async (id) => makeSession({ id, title: `saved ${id}` }));
});

describe('chat tabs', () => {
  it('opens, switches and closes tabs; the last tab is replaced by an empty one', () => {
    const first = chat().activeTabId;
    useChatStore.setState({ activeSession: makeSession({ id: 's1', title: 'Birinci' }) });

    const second = chat().openTab();

    expect(chat().tabOrder).toEqual([first, second]);
    expect(chat().activeTabId).toBe(second);
    expect(chat().activeSession).toBeNull();
    expect(readTab(chat(), first)?.activeSession?.title).toBe('Birinci');

    chat().activateTab(first);
    expect(chat().activeSession?.title).toBe('Birinci');
    chat().cycleTab(1);
    expect(chat().activeTabId).toBe(second);
    chat().cycleTab(1);
    expect(chat().activeTabId).toBe(first);

    chat().closeTab(first);
    expect(chat().tabOrder).toEqual([second]);
    expect(chat().activeTabId).toBe(second);
    chat().closeTab(second);
    expect(chat().tabOrder).toHaveLength(1);
    expect(chat().activeSession).toBeNull();
  });

  it('a turn keeps streaming into its tab while another tab is shown', async () => {
    const streams = controllableStreams();
    const first = chat().activeTabId;
    chat().sendMessage('uzun iş', []);
    streams[0].emit({ type: 'session', text: 'sa' });

    const second = chat().openTab();
    streams[0].emit({ type: 'tool_start', tool: makeTool({ callId: 'c1' }) });
    streams[0].emit({ type: 'usage', promptTokens: 7, completionTokens: 3 });

    // The shown tab is untouched; the background tab received the events.
    expect(chat().activeTabId).toBe(second);
    expect(chat().isStreaming).toBe(false);
    expect(chat().streamingTools).toHaveLength(0);
    const background = readTab(chat(), first)!;
    expect(background.isStreaming).toBe(true);
    expect(background.streamingTools.map((t) => t.callId)).toEqual(['c1']);
    expect(background.activeSession?.id).toBe('sa');
    expect(chat().sessionTokenTotal).toBe(10);
    // An app update must still see the turn that runs out of sight.
    expect(anyTabStreaming(chat())).toBe(true);

    chat().activateTab(first);
    expect(chat().isStreaming).toBe(true);
    expect(chat().streamingTools).toHaveLength(1);

    chat().activateTab(second);
    await streams[0].end();
    const done = readTab(chat(), first)!;
    expect(done.isStreaming).toBe(false);
    expect(done.activeSession).toMatchObject({ id: 'sa', title: 'saved sa' });
    expect(chat().activeSession).toBeNull();
  });

  it('two turns stream at the same time in tabs of different workspaces, each into its own tab', async () => {
    const streams = controllableStreams();
    const first = chat().activeTabId;
    chat().sendMessage('a işi', []);
    streams[0].emit({ type: 'session', text: 'sa' });

    // Another workspace is opened while the first turn runs: its tab stays, a new one comes up.
    useWorkspace('/ws/b');
    chat().resetForWorkspace([]);
    const second = chat().activeTabId;
    chat().sendMessage('b işi', []);

    expect(streams).toHaveLength(2);
    expect(streams.map((s) => s.payload.workspacePath)).toEqual(['/ws/a', '/ws/b']);
    streams[1].emit({ type: 'session', text: 'sb' });
    streams[0].emit({ type: 'tool_start', tool: makeTool({ callId: 'from-a' }) });
    streams[1].emit({ type: 'tool_start', tool: makeTool({ callId: 'from-b' }) });

    expect(readTab(chat(), first)).toMatchObject({ isStreaming: true });
    expect(readTab(chat(), first)?.streamingTools.map((t) => t.callId)).toEqual(['from-a']);
    expect(chat()).toMatchObject({ activeTabId: second, isStreaming: true });
    expect(chat().streamingTools.map((t) => t.callId)).toEqual(['from-b']);

    await streams[1].end();
    expect(chat().isStreaming).toBe(false);
    expect(readTab(chat(), first)?.isStreaming).toBe(true);
    await streams[0].end();
    expect(readTab(chat(), first)?.isStreaming).toBe(false);
  });

  it('a second turn on the same workspace waits for the running one, then starts on its own', async () => {
    const streams = controllableStreams();
    const first = chat().activeTabId;
    chat().sendMessage('birinci', []);
    const second = chat().openTab();

    chat().sendMessage('ikinci', ['src/a.ts']);

    expect(streams).toHaveLength(1);
    expect(chat().waitingTurn).toEqual(['ikinci', ['src/a.ts'], undefined, undefined, undefined]);
    expect(chat().isStreaming).toBe(false);
    // More messages in the waiting tab queue behind it.
    chat().sendMessage('üçüncü', []);
    expect(chat().queuedPrompts.map((q) => q.prompt)).toEqual(['üçüncü']);

    await streams[0].end();

    expect(streams).toHaveLength(2);
    expect(streams[1].payload).toMatchObject({ userPrompt: 'ikinci', attachedFiles: ['src/a.ts'] });
    expect(chat()).toMatchObject({ activeTabId: second, isStreaming: true, waitingTurn: null });
    expect(readTab(chat(), first)?.isStreaming).toBe(false);
  });

  it('a waiting turn can be cancelled and never starts', async () => {
    const streams = controllableStreams();
    chat().sendMessage('birinci', []);
    chat().openTab();
    chat().sendMessage('ikinci', []);

    chat().cancelWaitingTurn();
    await streams[0].end();

    expect(streams).toHaveLength(1);
    expect(chat().waitingTurn).toBeNull();
  });

  it('closing a tab stops its running turn and frees the workspace for the next one', async () => {
    const streams = controllableStreams();
    const first = chat().activeTabId;
    chat().sendMessage('birinci', []);
    chat().openTab();
    chat().sendMessage('ikinci', []);
    expect(chat().waitingTurn).not.toBeNull();

    chat().closeTab(first);
    await flush();
    await flush();

    expect(streams[0].signal?.aborted).toBe(true);
    expect(chat().tabOrder).not.toContain(first);
    expect(streams).toHaveLength(2);
    expect(chat().isStreaming).toBe(true);
  });

  it('a background tab drains its own queue when its turn ends', async () => {
    const streams = controllableStreams();
    const first = chat().activeTabId;
    chat().sendMessage('birinci', []);
    chat().sendMessage('sonra', []);
    chat().openTab();

    await streams[0].end();

    expect(streams).toHaveLength(2);
    expect(streams[1].payload.userPrompt).toBe('sonra');
    expect(readTab(chat(), first)).toMatchObject({ isStreaming: true, queuedPrompts: [] });
    expect(chat().isStreaming).toBe(false);
  });

  it('a tab whose chat belongs to another workspace refuses to send', async () => {
    const streams = controllableStreams();
    chat().sendMessage('birinci', []);
    await streams[0].end();
    useWorkspace('/ws/b');

    chat().sendMessage('ikinci', []);

    expect(streams).toHaveLength(1);
  });

  it('selecting a session that is open in another tab shows that tab', async () => {
    const first = chat().activeTabId;
    await chat().selectSession('s1');
    chat().openTab();

    await chat().selectSession('s1');

    expect(chat().activeTabId).toBe(first);
    expect(chat().tabOrder).toHaveLength(2);
  });

  it('newChatTab reuses an empty tab instead of opening another', () => {
    const first = chat().activeTabId;
    expect(chat().newChatTab()).toBe(first);
    useChatStore.setState({ activeSession: makeSession() });
    const second = chat().newChatTab();
    expect(second).not.toBe(first);
    chat().activateTab(first);
    expect(chat().newChatTab()).toBe(second);
  });
});
