import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { makeApproval, makeSession } from '../../../test/factories';
import { resetStores } from '../../../test/resetStores';
import { useChatStore } from '../store';
import { MessageList } from './MessageList';
import { PendingApprovalsDock } from './PendingApprovalsDock';

const LONG_ANSWER = '## Build & Terminal Verification Steps\n\n' + 'Adım satırı.\n'.repeat(40) + 'SON SATIR';

let scrollSpy: ReturnType<typeof vi.fn>;

beforeEach(() => {
  vi.restoreAllMocks();
  resetStores();
  scrollSpy = vi.fn();
  Element.prototype.scrollIntoView = scrollSpy as unknown as typeof Element.prototype.scrollIntoView;
});

afterEach(() => {
  delete (Element.prototype as { scrollIntoView?: unknown }).scrollIntoView;
});

describe('MessageList with a pending terminal approval', () => {
  it('shows the approval after the streamed answer, as the last block above the composer', () => {
    useChatStore.setState({
      activeSession: makeSession({ messages: [] }),
      isStreaming: true,
      streamingText: LONG_ANSWER,
      queuedPrompts: [{ id: 'q1', prompt: 'sıradaki istek', attachedFiles: [] }],
      pendingTerminalApprovals: [makeApproval({ approvalId: 'ap-build', command: 'npm run build' })]
    });

    render(<MessageList setPrompt={() => {}} onBackgroundClick={() => {}} />);

    const dock = screen.getByRole('region', { name: 'Onay bekleyen işlemler' });
    expect(dock).toHaveTextContent('npm run build');
    const lastLine = screen.getByText('SON SATIR');
    const queued = screen.getByText(/sıradaki istek/);
    expect(lastLine.compareDocumentPosition(dock) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(queued.compareDocumentPosition(dock) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    // Nothing visible comes after the dock in the scroll area (only the invisible scroll anchor).
    expect(dock.nextElementSibling?.textContent ?? '').toBe('');
  });

  it('renders the approval exactly once (not also inside the live turn)', () => {
    useChatStore.setState({
      isStreaming: true,
      streamingText: 'derleniyor',
      pendingTerminalApprovals: [makeApproval({ approvalId: 'ap-1', command: 'dotnet build' })]
    });

    render(<MessageList setPrompt={() => {}} onBackgroundClick={() => {}} />);

    expect(screen.getAllByText('dotnet build')).toHaveLength(1);
    expect(screen.getAllByText('Terminal Komutu Onayı Bekleniyor')).toHaveLength(1);
  });
});

describe('PendingApprovalsDock', () => {
  it('renders nothing without pending approvals', () => {
    const { container } = render(<PendingApprovalsDock />);
    expect(container).toBeEmptyDOMElement();
  });

  it('scrolls itself into view when a new approval arrives', () => {
    render(<PendingApprovalsDock />);
    expect(scrollSpy).not.toHaveBeenCalled();

    act(() => useChatStore.setState({ pendingTerminalApprovals: [makeApproval({ approvalId: 'a' })] }));

    expect(scrollSpy).toHaveBeenCalledTimes(1);
    expect(scrollSpy).toHaveBeenCalledWith({ behavior: 'smooth', block: 'end' });
    const dock = screen.getByRole('region', { name: 'Onay bekleyen işlemler' });
    expect(scrollSpy.mock.contexts[0]).toBe(dock);
  });

  it('resolves the approval through the chat store', async () => {
    const resolve = vi.spyOn(useChatStore.getState(), 'resolveTerminalApproval').mockResolvedValue();
    useChatStore.setState({ pendingTerminalApprovals: [makeApproval({ approvalId: 'ap-9' })] });
    render(<PendingApprovalsDock />);

    await userEvent.click(screen.getByRole('button', { name: /Çalıştır \(Onayla\)/ }));

    expect(resolve).toHaveBeenCalledWith('ap-9', 'approve');
  });
});
