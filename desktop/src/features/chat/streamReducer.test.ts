import { describe, expect, it } from 'vitest';
import { makeApproval, makeDiff, makeSession, makeTool } from '../../test/factories';
import type { AgentStreamEvent } from '../../types/api';
import { beginStream, initialStreamState, reduceStreamEvent, resolveActiveSession } from './streamReducer';

const run = (events: AgentStreamEvent[], from = initialStreamState) => events.reduce(reduceStreamEvent, from);

describe('reduceStreamEvent', () => {
  it('session: stores the session id the backend resolved', () => {
    expect(run([{ type: 'session', text: 'abc' }]).resolvedSessionId).toBe('abc');
    expect(run([{ type: 'session' }]).resolvedSessionId).toBe('');
  });

  it('delta: appends text chunks in order', () => {
    const s = run([{ type: 'delta', text: 'Mer' }, { type: 'delta', text: 'haba' }, { type: 'delta' }]);
    expect(s.streamingText).toBe('Merhaba');
  });

  it('reasoning: appends to the reasoning buffer without touching the answer text', () => {
    const s = run([
      { type: 'reasoning', text: 'think ' },
      { type: 'reasoning', text: 'more' }
    ]);
    expect(s.streamingReasoning).toBe('think more');
    expect(s.streamingText).toBe('');
  });

  it('tool_start: appends a running tool record', () => {
    const s = run([{ type: 'tool_start', tool: makeTool({ callId: 'a' }) }]);
    expect(s.streamingTools).toHaveLength(1);
    expect(s.streamingTools[0].callId).toBe('a');
  });

  it('tool_result: replaces the matching running record', () => {
    const s = run([
      { type: 'tool_start', tool: makeTool({ callId: 'a' }) },
      { type: 'tool_start', tool: makeTool({ callId: 'b' }) },
      { type: 'tool_result', tool: makeTool({ callId: 'a', durationMs: 42, resultContent: 'ok' }) }
    ]);
    expect(s.streamingTools.map((t) => t.callId)).toEqual(['a', 'b']);
    expect(s.streamingTools[0]).toMatchObject({ durationMs: 42, resultContent: 'ok' });
    expect(s.streamingTools[1].durationMs).toBe(0);
  });

  it('diff_created: adds a diff and replaces one with the same id', () => {
    const s = run([
      { type: 'diff_created', diff: makeDiff({ id: 'd1', addedLines: 1 }) },
      { type: 'diff_created', diff: makeDiff({ id: 'd2' }) },
      { type: 'diff_created', diff: makeDiff({ id: 'd1', addedLines: 9 }) }
    ]);
    expect(s.streamingDiffs.map((d) => d.id)).toEqual(['d1', 'd2']);
    expect(s.streamingDiffs[0].addedLines).toBe(9);
  });

  it('terminal_approval: queues an approval once per approval id', () => {
    const s = run([
      { type: 'terminal_approval', approval: makeApproval({ approvalId: 'x' }) },
      { type: 'terminal_approval', approval: makeApproval({ approvalId: 'x' }) },
      { type: 'terminal_approval', approval: makeApproval({ approvalId: 'y' }) }
    ]);
    expect(s.pendingTerminalApprovals.map((a) => a.approvalId)).toEqual(['x', 'y']);
  });

  it('subagent: leaves the chat stream state untouched', () => {
    const before = run([{ type: 'delta', text: 'hi' }]);
    expect(reduceStreamEvent(before, { type: 'subagent' })).toBe(before);
  });

  it('usage: accumulates prompt and completion tokens', () => {
    const s = run([
      { type: 'usage', promptTokens: 100, completionTokens: 20 },
      { type: 'usage', promptTokens: 5 }
    ]);
    expect(s.sessionTokenTotal).toBe(125);
  });

  it('usage: keeps the cache tokens and estimated cost of the turn', () => {
    const s = run([
      { type: 'usage', promptTokens: 1200, completionTokens: 100, cacheReadTokens: 800, estimatedCostUsd: 0.0042 }
    ]);
    expect(s.turnUsage).toEqual({
      promptTokens: 1200,
      completionTokens: 100,
      cacheReadTokens: 800,
      cacheCreationTokens: 0,
      estimatedCostUsd: 0.0042
    });
  });

  it('usage: a model without a price reports tokens and no cost', () => {
    const s = run([{ type: 'usage', promptTokens: 50, completionTokens: 5, estimatedCostUsd: null }]);
    expect(s.turnUsage).toMatchObject({ promptTokens: 50, completionTokens: 5, estimatedCostUsd: null });
  });

  it('beginStream drops the usage of the previous turn', () => {
    const used = run([{ type: 'usage', promptTokens: 50, estimatedCostUsd: 1 }]);
    expect(beginStream(used, 's1').turnUsage).toBeNull();
  });

  it('error: records the error message', () => {
    const typed = {
      kind: 'RateLimit' as const,
      userMessage: 'Model sağlayıcısının istek limiti doldu. 4 kez denendi.',
      detail: 'LLM API Error (429): {"error":{"code":429}}'
    };
    expect(run([{ type: 'error', text: typed.userMessage, error: typed }]).streamError).toEqual(typed);
    // Without a typed payload the raw text is kept out of the user-facing message.
    const legacy = run([{ type: 'error', text: 'Connection refused' }]).streamError;
    expect(legacy).toMatchObject({ kind: 'Unknown', detail: 'Connection refused' });
    expect(legacy?.userMessage).not.toContain('Connection refused');
  });

  it('done: marks the stream as finished', () => {
    expect(run([{ type: 'done' }]).streamDone).toBe(true);
  });

  it('done: keeps the reason the backend stopped the turn early, and the next turn clears it', () => {
    expect(run([{ type: 'done' }]).stopReason).toBeNull();
    expect(run([{ type: 'done', stopReason: null }]).stopReason).toBeNull();

    const stopped = run([
      { type: 'delta', text: 'partial' },
      { type: 'done', stopReason: 'repeated_tool_call' }
    ]);
    expect(stopped).toMatchObject({ streamDone: true, stopReason: 'repeated_tool_call' });

    expect(beginStream(stopped, 's1').stopReason).toBeNull();
  });

  it('ignores events whose payload is missing', () => {
    const s = run([
      { type: 'tool_start' },
      { type: 'tool_result' },
      { type: 'diff_created' },
      { type: 'terminal_approval' }
    ]);
    expect(s).toEqual(initialStreamState);
  });

  describe('out-of-order events', () => {
    it('tool_result before tool_start still yields one finished record', () => {
      const result = makeTool({ callId: 'a', durationMs: 7, resultContent: 'done' });
      const s = run([
        { type: 'tool_result', tool: result },
        { type: 'tool_start', tool: makeTool({ callId: 'a' }) }
      ]);
      expect(s.streamingTools).toEqual([result]);
    });

    it('a duplicated tool_start does not add a second record', () => {
      const s = run([
        { type: 'tool_start', tool: makeTool({ callId: 'a' }) },
        { type: 'tool_start', tool: makeTool({ callId: 'a' }) }
      ]);
      expect(s.streamingTools).toHaveLength(1);
    });

    it('delta and tool events arriving before the session event are kept', () => {
      const s = run([
        { type: 'delta', text: 'early' },
        { type: 'tool_start', tool: makeTool({ callId: 'a' }) },
        { type: 'session', text: 'late-session' }
      ]);
      expect(s).toMatchObject({ streamingText: 'early', resolvedSessionId: 'late-session' });
      expect(s.streamingTools).toHaveLength(1);
    });

    it('events after done are still applied (done is not a hard stop)', () => {
      const s = run([{ type: 'done' }, { type: 'delta', text: 'tail' }, { type: 'usage', completionTokens: 3 }]);
      expect(s).toMatchObject({ streamDone: true, streamingText: 'tail', sessionTokenTotal: 3 });
    });
  });

  it('retrying: shows the retry status until the next event arrives', () => {
    const retry = { attempt: 2, maxAttempts: 4, delaySeconds: 1, kind: 'Overloaded' as const };
    const waiting = run([{ type: 'retrying', retry }]);
    expect(waiting.retryStatus).toEqual(retry);
    expect(run([{ type: 'retrying' }]).retryStatus).toBeNull();

    const second = { ...retry, attempt: 3, delaySeconds: 2 };
    expect(run([{ type: 'retrying', retry: second }], waiting).retryStatus).toEqual(second);
    expect(run([{ type: 'delta', text: 'Merhaba' }], waiting)).toMatchObject({
      retryStatus: null,
      streamingText: 'Merhaba'
    });
    expect(run([{ type: 'error', text: 'x' }], waiting).retryStatus).toBeNull();
  });

  it('text_replace: replaces the streamed answer text', () => {
    const s = run([
      { type: 'delta', text: 'Kod:\n```ts\nx\n```' },
      { type: 'text_replace', text: '' }
    ]);
    expect(s.streamingText).toBe('');
  });

  it('checkpoint_wait: says why tools wait until the restore point (or any other event) arrives', () => {
    const text = 'Geri dönüş noktası hazırlanıyor…';
    const waiting = run([{ type: 'checkpoint_wait', text }]);
    expect(waiting.waitStatus).toBe(text);
    expect(run([{ type: 'checkpoint_wait' }]).waitStatus).toBeNull();
    expect(run([{ type: 'checkpoint', messageId: 'm1' }], waiting).waitStatus).toBeNull();
    expect(run([{ type: 'delta', text: 'x' }], waiting).waitStatus).toBeNull();
  });

  it('compaction_start / compaction: marks the summary call as running, then as finished', () => {
    const running = run([{ type: 'compaction_start' }]);
    expect(running.isCompacting).toBe(true);

    const done = run([{ type: 'compaction', compaction: { status: 'Compacted' } }], running);
    expect(done.isCompacting).toBe(false);
  });

  it('compaction_failed: the turn goes on, so the indicator is cleared', () => {
    const s = run([{ type: 'compaction_start' }, { type: 'compaction_failed', text: 'Sohbet özetlenemedi' }]);
    expect(s.isCompacting).toBe(false);
    expect(s.streamError).toBeNull();
  });

  it('usage: records the context size and keeps the last one when an event has none', () => {
    const first = run([{ type: 'usage', promptTokens: 10, contextUsedTokens: 800, contextLimitTokens: 2000 }]);
    expect(first.contextUsage).toEqual({ usedTokens: 800, limitTokens: 2000 });

    expect(run([{ type: 'usage', promptTokens: 5 }], first).contextUsage).toEqual({
      usedTokens: 800,
      limitTokens: 2000
    });
  });

  it('beginStream keeps the last known context size and clears the compaction indicator', () => {
    const before = run([
      { type: 'usage', contextUsedTokens: 800, contextLimitTokens: 2000 },
      { type: 'compaction_start' }
    ]);

    expect(beginStream(before, 's1')).toMatchObject({
      isCompacting: false,
      contextUsage: { usedTokens: 800, limitTokens: 2000 }
    });
  });

  it('does not mutate the previous state', () => {
    const before = run([{ type: 'tool_start', tool: makeTool({ callId: 'a' }) }]);
    const snapshot = structuredClone(before);
    reduceStreamEvent(before, { type: 'tool_result', tool: makeTool({ callId: 'a', durationMs: 1 }) });
    expect(before).toEqual(snapshot);
  });
});

describe('beginStream', () => {
  it('clears per-turn fields but keeps the token total', () => {
    const dirty = run([
      { type: 'delta', text: 'x' },
      { type: 'tool_start', tool: makeTool() },
      { type: 'usage', promptTokens: 10 },
      { type: 'error', text: 'boom' },
      { type: 'done' }
    ]);
    expect(beginStream(dirty, 's9')).toEqual({ ...initialStreamState, resolvedSessionId: 's9', sessionTokenTotal: 10 });
  });
});

describe('resolveActiveSession', () => {
  const meta = {
    userPrompt: 'a'.repeat(60),
    workspacePath: '/ws',
    modeId: 'plan',
    providerId: 'p',
    modelId: 'm',
    nowIso: '2026-02-02T00:00:00Z'
  };

  it('keeps the current session when the id matches', () => {
    const current = makeSession({ id: 's1' });
    expect(resolveActiveSession(current, 's1', meta)).toBe(current);
  });

  it('creates a placeholder titled after the first 44 characters of the prompt', () => {
    const next = resolveActiveSession(null, 'new', meta);
    expect(next).toMatchObject({ id: 'new', title: 'a'.repeat(44), activeModeId: 'plan', messages: [] });
  });
});

describe('hook events', () => {
  it('collects hook runs of the turn and clears them when the next turn begins', () => {
    const hookRun = {
      event: 'PreToolUse' as const,
      source: 'user' as const,
      name: 'node guard.js',
      hookKey: 'k',
      toolName: 'write_file',
      outcome: 'blocked' as const,
      exitCode: 2,
      durationMs: 12,
      message: 'no',
      finishedAtUtc: '2026-12-14T10:00:00Z'
    };
    let state = reduceStreamEvent(initialStreamState, { type: 'hook', hook: hookRun });
    state = reduceStreamEvent(state, { type: 'hook' });

    expect(state.hookRuns).toEqual([hookRun]);
    expect(beginStream(state, 's2').hookRuns).toEqual([]);
  });
});
