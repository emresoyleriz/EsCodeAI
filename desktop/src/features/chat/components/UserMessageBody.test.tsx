import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { UserMessageBody, USER_MESSAGE_PREVIEW_LINES } from './UserMessageBody';

describe('UserMessageBody', () => {
  it('shows a short message as typed, without reading it as Markdown', () => {
    const { container } = render(<UserMessageBody content={'**kalın değil**\n- liste değil'} />);
    expect(container.textContent).toBe('**kalın değil**\n- liste değil');
    expect(container.querySelector('strong, ul')).toBeNull();
    expect(screen.queryByRole('button')).toBeNull();
  });

  it('shows fenced code as a code block', () => {
    render(<UserMessageBody content={'şunu düzelt:\n```ts\nconst a = 1;\n```\nteşekkürler'} />);
    expect(screen.getByText('ts')).toBeTruthy();
    expect(screen.getByText('const a = 1;', { exact: false }).tagName).toBe('PRE');
    expect(screen.getByText('teşekkürler')).toBeTruthy();
  });

  it('cuts a long message until the user asks for the rest', () => {
    const lines = Array.from({ length: 40 }, (_, i) => `satır ${i + 1}`);
    render(<UserMessageBody content={lines.join('\n')} />);

    expect(screen.queryByText(/satır 40/)).toBeNull();
    expect(screen.getByText(new RegExp(`satır ${USER_MESSAGE_PREVIEW_LINES}$`))).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: /Devamını göster \(40 satır\)/ }));
    expect(screen.getByText(/satır 40/)).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Daha az göster' })).toBeTruthy();
  });
});
