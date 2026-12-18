import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { RichMarkdownBlock } from './RichMarkdownBlock';

function show(text: string, onOpenFile = vi.fn()) {
  return render(<RichMarkdownBlock text={text} knownFiles={new Set()} onOpenFile={onOpenFile} />);
}

describe('RichMarkdownBlock', () => {
  it('renders a GFM table with header, rows and column alignment', () => {
    show(['| Ad | Puan |', '|:---|---:|', '| Ali | **9** |', '| Ece | 7 |'].join('\n'));

    expect(screen.getAllByRole('columnheader').map((c) => c.textContent)).toEqual(['Ad', 'Puan']);
    expect(screen.getAllByRole('row')).toHaveLength(3);
    const cell = screen.getByRole('cell', { name: '9' });
    expect(cell.style.textAlign).toBe('right');
    expect(cell.querySelector('strong')).not.toBeNull();
  });

  it('does not turn prose with a pipe into a table', () => {
    const { container } = show('a | b\nikinci satır');
    expect(container.querySelector('table')).toBeNull();
  });

  it('renders links and bare URLs, and copies the address on click', () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.assign(navigator, { clipboard: { writeText } });
    show('Bkz. [belgeler](https://example.com/docs) ve https://example.org/a.');

    const link = screen.getByRole('link', { name: 'belgeler' });
    expect(link.getAttribute('href')).toBe('https://example.com/docs');
    expect(screen.getByRole('link', { name: 'https://example.org/a' })).toBeTruthy();
    fireEvent.click(link);
    expect(writeText).toHaveBeenCalledWith('https://example.com/docs');
  });

  it('never makes a link from a script or file address', () => {
    show('[tıkla](javascript:alert(1)) [dosya](file:///etc/passwd)');
    expect(screen.queryByRole('link')).toBeNull();
  });

  it('renders italic and strikethrough but leaves arithmetic and snake_case alone', () => {
    const { container } = show('*eğik* ve _eğik_ ve ~~silindi~~; 2 * 3 * 4 ve my_var_name');
    expect(container.querySelectorAll('em')).toHaveLength(2);
    expect(container.querySelector('del')?.textContent).toBe('silindi');
    expect(container.textContent).toContain('2 * 3 * 4 ve my_var_name');
  });

  it('nests indented list items under their parent', () => {
    const { container } = show(['- bir', '  - bir.a', '  - bir.b', '- iki', '  1. iki.1'].join('\n'));
    const top = container.querySelector('.md-prose > ul')!;
    expect(top.querySelectorAll(':scope > li')).toHaveLength(2);
    expect(top.querySelector(':scope > li > ul')?.querySelectorAll('li')).toHaveLength(2);
    expect(top.querySelector(':scope > li > ol')?.textContent).toBe('iki.1');
  });

  it('renders a block quote with its own formatting', () => {
    const { container } = show('> **Not:** dikkat\n> ikinci satır\n\nnormal');
    const quote = container.querySelector('blockquote')!;
    expect(quote.querySelectorAll('p')).toHaveLength(2);
    expect(quote.querySelector('strong')?.textContent).toBe('Not:');
  });

  it('still opens file chips and renders task lists', () => {
    const onOpenFile = vi.fn();
    show('- [x] `src/app.ts` güncellendi\n- [ ] test yaz', onOpenFile);
    fireEvent.click(screen.getByTitle('Editörde aç: src/app.ts'));
    expect(onOpenFile).toHaveBeenCalledWith('src/app.ts');
    expect(screen.getAllByRole('checkbox')).toHaveLength(2);
  });
});
