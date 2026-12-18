import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { languageIdOf, registerCodeColorizer } from './codeHighlight';
import { CollapsibleCodeBlock } from './components/CollapsibleCodeBlock';

afterEach(() => registerCodeColorizer(null));

describe('languageIdOf', () => {
  it('maps fence labels to Monaco language ids', () => {
    expect(languageIdOf('ts')).toBe('typescript');
    expect(languageIdOf('C#')).toBe('csharp');
    expect(languageIdOf('bash')).toBe('shell');
    expect(languageIdOf('python title="a.py"')).toBe('python');
    expect(languageIdOf('go')).toBe('go');
  });

  it('treats unlabelled and plain blocks as text', () => {
    expect(languageIdOf('code')).toBeNull();
    expect(languageIdOf('')).toBeNull();
    expect(languageIdOf('text')).toBeNull();
  });
});

describe('CollapsibleCodeBlock', () => {
  const long = Array.from({ length: 40 }, (_, i) => `line ${i}`).join('\n');

  it('opens a short finished block and keeps a long one closed', () => {
    const { container, rerender } = render(<CollapsibleCodeBlock lang="ts" code={'const a = 1;\n'} />);
    expect(container.querySelector('pre')?.textContent).toBe('const a = 1;\n');
    expect(screen.getByText(/· 1 satır/)).toBeTruthy();

    rerender(<CollapsibleCodeBlock key="long" lang="ts" code={long} />);
    expect(container.querySelector('pre')).toBeNull();
  });

  it('keeps a block closed while it is streaming and remembers the user toggle', () => {
    const { container, rerender } = render(<CollapsibleCodeBlock lang="ts" code="const a" streaming />);
    expect(container.querySelector('pre')).toBeNull();

    fireEvent.click(screen.getByText('ts'));
    expect(container.querySelector('pre')).not.toBeNull();
    rerender(<CollapsibleCodeBlock lang="ts" code={long} streaming />);
    expect(container.querySelector('pre')).not.toBeNull();
  });

  it('shows plain text first, then the colorizer output once it is registered', async () => {
    const colorize = vi.fn().mockResolvedValue('<span class="mtk5">const</span>');
    const { container } = render(<CollapsibleCodeBlock lang="ts" code="const" />);
    expect(container.querySelector('pre[data-highlighted]')).toBeNull();

    act(() => registerCodeColorizer(colorize));

    await waitFor(() => expect(container.querySelector('pre[data-highlighted] .mtk5')?.textContent).toBe('const'));
    expect(colorize).toHaveBeenCalledWith('const', 'typescript');
  });

  it('does not colorize plain text or streaming blocks', () => {
    const colorize = vi.fn().mockResolvedValue('<span>x</span>');
    registerCodeColorizer(colorize);
    render(<CollapsibleCodeBlock lang="code" code="x" />);
    render(<CollapsibleCodeBlock lang="ts" code="x" streaming defaultExpanded />);
    expect(colorize).not.toHaveBeenCalled();
  });
});
