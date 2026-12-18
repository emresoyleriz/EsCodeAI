import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useLayoutStore } from '../../app/layoutStore';
import { apiClient } from '../../services/apiClient';
import { useToastStore } from '../../shared/stores/toastStore';
import { makeApproval, makeSession, makeSettings, makeTool, makeWorkspace } from '../../test/factories';
import { resetStores } from '../../test/resetStores';
import type { AgentStreamEvent, ChatSession } from '../../types/api';
import { useWorkspaceStore } from '../explorer/store';
import { useSettingsStore } from '../settings/store';
import { useChatStore } from './store';

type OnEvent = (evt: AgentStreamEvent) => void;

beforeEach(() => {
  vi.restoreAllMocks();
  resetStores();
});

describe('chatStore', () => {
  it('sendMessage queues the prompt while a turn is streaming', () => {
    const stream = vi.spyOn(apiClient, 'streamChatTurn');
    useChatStore.setState({ isStreaming: true });

    useChatStore.getState().sendMessage('second', ['src/a.ts'], 'ask');

    expect(useChatStore.getState().queuedPrompts).toMatchObject([
      { prompt: 'second', attachedFiles: ['src/a.ts'], overrideModeId: 'ask' }
    ]);
    expect(stream).not.toHaveBeenCalled();
  });

  it('drainQueue sends the oldest queued prompt once streaming has stopped', () => {
    const stream = vi.spyOn(apiClient, 'streamChatTurn').mockResolvedValue(undefined);
    useChatStore.setState({
      queuedPrompts: [
        { id: 'q1', prompt: 'a', attachedFiles: ['src/a.ts'] },
        { id: 'q2', prompt: 'b', attachedFiles: [] }
      ],
      isStreaming: true
    });

    expect(useChatStore.getState().drainQueue()).toBe(false);
    useChatStore.setState({ isStreaming: false });
    expect(useChatStore.getState().drainQueue()).toBe(true);

    expect(useChatStore.getState().queuedPrompts.map((q) => q.prompt)).toEqual(['b']);
    // The queued message is sent with the files that were attached when it was typed.
    expect(stream.mock.calls[0][0]).toMatchObject({ userPrompt: 'a', attachedFiles: ['src/a.ts'] });
  });

  it('removeQueuedPrompt drops one waiting message', () => {
    useChatStore.setState({
      queuedPrompts: [
        { id: 'q1', prompt: 'a', attachedFiles: [] },
        { id: 'q2', prompt: 'b', attachedFiles: [] }
      ]
    });

    useChatStore.getState().removeQueuedPrompt('q1');

    expect(useChatStore.getState().queuedPrompts.map((q) => q.id)).toEqual(['q2']);
  });

  it('executeTurn applies stream events, then reloads the session from the backend', async () => {
    const saved = makeSession({ id: 'srv-1', title: 'from server' });
    vi.spyOn(apiClient, 'getChatSession').mockResolvedValue(saved);
    vi.spyOn(apiClient, 'getChatSessions').mockResolvedValue([saved]);
    let duringStream: ReturnType<typeof useChatStore.getState> | undefined;
    vi.spyOn(apiClient, 'streamChatTurn').mockImplementation(async (_payload, onEvent: OnEvent) => {
      onEvent({ type: 'session', text: 'srv-1' });
      onEvent({ type: 'tool_start', tool: makeTool({ callId: 'c1' }) });
      onEvent({ type: 'usage', promptTokens: 10, completionTokens: 5 });
      duringStream = useChatStore.getState();
    });

    await useChatStore.getState().executeTurn('merhaba dünya', []);

    expect(duringStream).toMatchObject({ isStreaming: true, resolvedSessionId: 'srv-1' });
    expect(duringStream?.activeSession).toMatchObject({ id: 'srv-1', title: 'merhaba dünya' });
    expect(duringStream?.streamingTools).toHaveLength(1);
    const after = useChatStore.getState();
    expect(after.isStreaming).toBe(false);
    expect(after.activeSession).toEqual(saved);
    expect(after.sessions).toEqual([saved]);
    expect(after.sessionTokenTotal).toBe(15);
  });

  it('executeTurn runs against the whole workspace when several roots are open', async () => {
    const workspace = makeWorkspace(['api', 'mobil']);
    useWorkspaceStore.setState({
      workspaceId: workspace.id,
      roots: workspace.roots,
      workspacePath: '/ws/api',
      refresh: vi.fn().mockResolvedValue(undefined)
    });
    const stream = vi.spyOn(apiClient, 'streamChatTurn').mockResolvedValue(undefined);

    await useChatStore.getState().executeTurn('rename the route in both projects', ['mobil:App.tsx']);
    useWorkspaceStore.setState({ roots: workspace.roots.slice(0, 1) });
    await useChatStore.getState().executeTurn('single folder again', []);

    expect(stream.mock.calls[0][0]).toMatchObject({
      workspaceId: 'ws-1',
      workspacePath: '/ws/api',
      attachedFiles: ['mobil:App.tsx']
    });
    expect(stream.mock.calls[1][0].workspaceId).toBeNull();
  });

  it('executeTurn keeps the typed agent error for the in-chat card and shows no raw toast', async () => {
    const error = {
      kind: 'RateLimit' as const,
      userMessage: 'Model sağlayıcısının istek limiti doldu. 4 kez denendi.',
      detail: 'LLM API Error (429): {"error":{"code":429}}'
    };
    vi.spyOn(apiClient, 'streamChatTurn').mockImplementation(async (_payload, onEvent: OnEvent) => {
      onEvent({ type: 'retrying', retry: { attempt: 2, maxAttempts: 4, delaySeconds: 1, kind: 'RateLimit' } });
      expect(useChatStore.getState().retryStatus).toMatchObject({ attempt: 2 });
      onEvent({ type: 'error', text: error.userMessage, error });
    });

    await useChatStore.getState().executeTurn('merhaba', []);

    expect(useChatStore.getState()).toMatchObject({ isStreaming: false, streamError: error, retryStatus: null });
    expect(useToastStore.getState().message).toBeNull();
  });

  it('executeTurn reports a transport failure as an error card with the raw text in the detail only', async () => {
    vi.spyOn(apiClient, 'streamChatTurn').mockRejectedValue(new Error('network down'));

    await useChatStore.getState().executeTurn('x', []);

    const { streamError, isStreaming } = useChatStore.getState();
    expect(streamError).toMatchObject({ kind: 'Network', detail: 'network down' });
    expect(streamError?.userMessage).not.toContain('network down');
    expect(isStreaming).toBe(false);
  });

  it('executeTurn shows a backend notice as a toast without touching the answer text', async () => {
    const notice = 'Bu model yerel araç çağrısını desteklemiyor, metin protokolü kullanılıyor.';
    vi.spyOn(apiClient, 'streamChatTurn').mockImplementation(async (_payload, onEvent: OnEvent) => {
      onEvent({ type: 'notice', text: notice });
    });

    await useChatStore.getState().executeTurn('merhaba', []);

    expect(useToastStore.getState().message).toBe(notice);
    expect(useChatStore.getState()).toMatchObject({ streamingText: '', streamError: null });
  });

  it('retryLastTurn re-sends the same user message and clears the previous error', async () => {
    const stream = vi.spyOn(apiClient, 'streamChatTurn').mockImplementation(async (_payload, onEvent: OnEvent) => {
      onEvent({ type: 'error', text: 'x', error: { kind: 'Overloaded', userMessage: 'Yoğun.', detail: '503' } });
    });
    await useChatStore.getState().executeTurn('aynı mesaj', ['src/a.ts'], 'plan');
    expect(useChatStore.getState().streamError).not.toBeNull();

    stream.mockImplementation(async () => {
      expect(useChatStore.getState().streamError).toBeNull();
    });
    useChatStore.getState().retryLastTurn();
    await vi.waitFor(() => expect(useChatStore.getState().isStreaming).toBe(false));

    expect(stream).toHaveBeenCalledTimes(2);
    expect(stream.mock.calls[1][0]).toMatchObject({
      userPrompt: 'aynı mesaj',
      attachedFiles: ['src/a.ts'],
      modeId: 'plan'
    });
    expect(useChatStore.getState().streamError).toBeNull();
  });

  it('retryLastTurn does nothing while a turn is streaming or before any turn was sent', () => {
    const stream = vi.spyOn(apiClient, 'streamChatTurn');

    useChatStore.getState().retryLastTurn();
    useChatStore.setState({ isStreaming: true, lastTurn: ['x', []] });
    useChatStore.getState().retryLastTurn();

    expect(stream).not.toHaveBeenCalled();
  });

  it('resolveTerminalApproval removes the approval and reloads settings for allow_always', async () => {
    const resolve = vi.spyOn(apiClient, 'resolveTerminalApproval').mockResolvedValue(undefined as never);
    const reloaded = makeSettings({ terminalApprovalPolicy: 'auto_all' });
    vi.spyOn(apiClient, 'getSettings').mockResolvedValue(reloaded);
    useChatStore.setState({
      pendingTerminalApprovals: [makeApproval({ approvalId: 'a' }), makeApproval({ approvalId: 'b' })]
    });

    await useChatStore.getState().resolveTerminalApproval('a', 'allow_always');

    expect(resolve).toHaveBeenCalledWith('a', 'allow_always');
    expect(useChatStore.getState().pendingTerminalApprovals.map((x) => x.approvalId)).toEqual(['b']);
    expect(useSettingsStore.getState().settings).toEqual(reloaded);
  });

  it('deleteAllSessions deletes every session and clears the active one', async () => {
    const del = vi.spyOn(apiClient, 'deleteChatSession').mockResolvedValue(undefined as never);
    useChatStore.setState({
      sessions: [makeSession({ id: '1' }), makeSession({ id: '2' })],
      activeSession: makeSession({ id: '1' })
    });

    await useChatStore.getState().deleteAllSessions();

    expect(del).toHaveBeenCalledTimes(2);
    expect(useChatStore.getState()).toMatchObject({ sessions: [], activeSession: null });
  });

  it('insertIntoPrompt reveals the chat pane and hands the text to the composer', () => {
    useLayoutStore.setState({ showChatPane: false });

    useChatStore.getState().insertIntoPrompt('@src/a.ts');

    expect(useLayoutStore.getState().showChatPane).toBe(true);
    expect(useChatStore.getState().externalPromptInsert).toBe('@src/a.ts');
  });

  it('buildPlan rejects paths outside plans/', async () => {
    const stream = vi.spyOn(apiClient, 'streamChatTurn');

    await useChatStore.getState().buildPlan('src/evil.md');

    expect(stream).not.toHaveBeenCalled();
    expect(useToastStore.getState().message).toContain('plans/');
  });

  describe('thinking level', () => {
    it('sends the selected level with the turn and remembers it', async () => {
      const stream = vi.spyOn(apiClient, 'streamChatTurn').mockResolvedValue(undefined);

      await useChatStore.getState().executeTurn('ilk', []);
      useChatStore.getState().setThinkingLevel('high');
      await useChatStore.getState().executeTurn('ikinci', []);

      expect(stream.mock.calls[0][0]).toMatchObject({ thinkingLevel: 'off' });
      expect(stream.mock.calls[1][0]).toMatchObject({ thinkingLevel: 'high' });
      expect(JSON.parse(localStorage.getItem('escode.thinkingLevel.v1') ?? 'null')).toBe('high');
    });

    it('thinking_unsupported: the model is remembered and later turns stop sending the parameter', async () => {
      const notice = 'Bu model thinking parametresini desteklemiyor.';
      useSettingsStore.setState({ selectedProviderId: 'local', selectedModelId: 'gemma' });
      useChatStore.setState({ thinkingLevel: 'medium' });
      const stream = vi
        .spyOn(apiClient, 'streamChatTurn')
        .mockImplementationOnce(async (_payload, onEvent: OnEvent) => {
          onEvent({ type: 'thinking_unsupported', text: notice });
          onEvent({ type: 'thinking_unsupported', text: notice });
        })
        .mockResolvedValue(undefined);

      await useChatStore.getState().executeTurn('bir', []);

      expect(stream.mock.calls[0][0]).toMatchObject({ thinkingLevel: 'medium' });
      expect(useChatStore.getState().thinkingUnsupportedModels).toEqual(['local::gemma']);
      expect(useToastStore.getState().message).toBe(notice);

      await useChatStore.getState().executeTurn('iki', []);
      expect(stream.mock.calls[1][0]).toMatchObject({ thinkingLevel: 'off' });

      // Another model still gets the selected level.
      useSettingsStore.setState({ selectedModelId: 'qwen' });
      await useChatStore.getState().executeTurn('üç', []);
      expect(stream.mock.calls[2][0]).toMatchObject({ thinkingLevel: 'medium' });
    });
  });

  it('a compaction event flags the older messages on screen and inserts the summary; a failed one only notifies', async () => {
    const message = (id: string, role: 'user' | 'assistant' | 'summary') =>
      ({ id, role, content: id, createdAtUtc: '2026-01-01T00:00:00Z' }) as ChatSession['messages'][number];
    const open = makeSession({
      id: 'srv-1',
      messages: [message('m0', 'user'), message('m1', 'assistant'), message('m2', 'user')]
    });
    vi.spyOn(apiClient, 'getChatSession').mockRejectedValue(new Error('offline'));
    let during: ReturnType<typeof useChatStore.getState> | undefined;
    vi.spyOn(apiClient, 'streamChatTurn').mockImplementation(async (_payload, onEvent: OnEvent) => {
      onEvent({ type: 'session', text: 'srv-1' });
      onEvent({ type: 'compaction_start' });
      const midway = useChatStore.getState().isCompacting;
      onEvent({
        type: 'compaction',
        compaction: { status: 'Compacted', summary: message('sum', 'summary'), compactedMessageIds: ['m0', 'm1'] }
      });
      onEvent({ type: 'compaction_failed', text: 'Sohbet özetlenemedi; eski mesajlar kırpılarak devam ediliyor.' });
      during = { ...useChatStore.getState(), isCompacting: midway };
    });
    useChatStore.setState({ activeSession: open });

    await useChatStore.getState().executeTurn('devam', []);

    expect(during?.isCompacting).toBe(true);
    const shown = useChatStore.getState().activeSession?.messages ?? [];
    expect(shown.map((m) => m.id)).toEqual(['m0', 'm1', 'sum', 'm2']);
    expect(shown.map((m) => Boolean(m.isCompacted))).toEqual([true, true, false, false]);
    expect(useChatStore.getState().isCompacting).toBe(false);
    expect(useChatStore.getState().streamError).toBeNull();
    expect(useToastStore.getState().message).toContain('Sohbet özetlenemedi');
  });

  it('compactSession does nothing while a turn is streaming and reports a failed request', async () => {
    const compact = vi.spyOn(apiClient, 'compactChatSession').mockRejectedValue(new Error('409 Conflict'));
    useChatStore.setState({ activeSession: makeSession({ id: 's1' }), isStreaming: true });

    await useChatStore.getState().compactSession();
    expect(compact).not.toHaveBeenCalled();

    useChatStore.setState({ isStreaming: false });
    await useChatStore.getState().compactSession();

    expect(compact).toHaveBeenCalledWith('s1');
    expect(useChatStore.getState().isCompacting).toBe(false);
    expect(useToastStore.getState().message).toContain('409');
  });

  it('usage of the turn is kept until the saved session is reloaded', async () => {
    const saved = makeSession({ id: 'srv-1' });
    let during: ReturnType<typeof useChatStore.getState> | undefined;
    const getSession = vi.spyOn(apiClient, 'getChatSession').mockImplementation(async () => {
      during = useChatStore.getState();
      return saved;
    });
    vi.spyOn(apiClient, 'getChatSessions').mockResolvedValue([saved]);
    vi.spyOn(apiClient, 'streamChatTurn').mockImplementation(async (_payload, onEvent: OnEvent) => {
      onEvent({ type: 'session', text: 'srv-1' });
      onEvent({ type: 'usage', promptTokens: 10, completionTokens: 5, cacheReadTokens: 4, estimatedCostUsd: 0.01 });
    });

    await useChatStore.getState().executeTurn('merhaba', []);

    expect(getSession).toHaveBeenCalledOnce();
    expect(during?.turnUsage).toMatchObject({ promptTokens: 10, cacheReadTokens: 4, estimatedCostUsd: 0.01 });
    expect(useChatStore.getState().turnUsage).toBeNull();
  });
});
