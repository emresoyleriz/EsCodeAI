import React from 'react';
import { pressable } from '../../../shared/helpers/a11y';
import { showToast } from '../../../shared/stores/toastStore';

const FILE_EXT_REGEX = /^[A-Za-z0-9_\-./\\]+\.(html|htm|css|scss|js|jsx|ts|tsx|cs|py|json|md|sql|yml|yaml|xml)$/i;

/** Only these may become a link; anything else (javascript:, file:, data: ...) stays plain text. */
const SAFE_URL = /^(https?:\/\/|mailto:)/i;

/**
 * Inline tokens, tried in this order at every position: `code`, [text](url), **bold**, ~~strike~~, *italic*,
 * _italic_ and bare http(s) URLs. A `*` or `_` only opens emphasis when text follows it directly, so `2 * 3` and
 * `snake_case_name` are left alone.
 */
const INLINE =
  /(`[^`]+`)|(\[[^\]]+\]\([^)\s]+\))|(\*\*[^*]+\*\*)|(~~[^~]+~~)|(\*[^*\s](?:[^*]*[^*\s])?\*)|((?<!\w)_[^_\s](?:[^_]*[^_\s])?_(?!\w))|(https?:\/\/[^\s<>)\]]+)/g;

const LINK = /^\[([^\]]+)\]\(([^)\s]+)\)$/;

interface InlineContext {
  knownFiles: Set<string>;
  onOpenFile: (relPath: string) => void;
}

/**
 * The app never opens windows or navigates away (see electron/main.cjs), so a link shows its target and a click
 * copies the address.
 */
const MarkdownLink: React.FC<{ url: string; children: React.ReactNode }> = ({ url, children }) => (
  <a
    className="md-link"
    href={url}
    target="_blank"
    rel="noreferrer noopener"
    title={`${url}\nTıklayınca adres kopyalanır`}
    onClick={(e) => {
      e.preventDefault();
      void navigator.clipboard?.writeText(url);
      showToast('Bağlantı adresi kopyalandı');
    }}
  >
    {children}
  </a>
);

/** Formats one line of prose: emphasis, inline code, links and clickable file chips. */
function renderInline(line: string, ctx: InlineContext, keyPrefix = 'i'): React.ReactNode[] {
  const out: React.ReactNode[] = [];
  let last = 0;
  let n = 0;
  for (const match of line.matchAll(INLINE)) {
    const tok = match[0];
    const at = match.index ?? 0;
    if (at > last) out.push(<React.Fragment key={`${keyPrefix}-t${n++}`}>{line.slice(last, at)}</React.Fragment>);
    last = at + tok.length;
    const key = `${keyPrefix}-${n++}`;

    if (match[1]) {
      const inner = tok.slice(1, -1).trim();
      if (ctx.knownFiles.has(inner.toLowerCase()) || FILE_EXT_REGEX.test(inner)) {
        out.push(
          <span
            key={key}
            className="md-file-link"
            {...pressable(() => ctx.onOpenFile(inner))}
            title={`Editörde aç: ${inner}`}
          >
            <span style={{ color: '#f97316', fontSize: 11 }}>&lt;/&gt;</span>
            {inner}
          </span>
        );
      } else {
        out.push(
          <code key={key} className="md-inline-code">
            {inner}
          </code>
        );
      }
    } else if (match[2]) {
      const link = LINK.exec(tok);
      if (link && SAFE_URL.test(link[2])) {
        out.push(
          <MarkdownLink key={key} url={link[2]}>
            {renderInline(link[1], ctx, key)}
          </MarkdownLink>
        );
      } else {
        out.push(<React.Fragment key={key}>{tok}</React.Fragment>);
      }
    } else if (match[3]) {
      out.push(
        <strong key={key} style={{ color: '#f4f4f5' }}>
          {renderInline(tok.slice(2, -2), ctx, key)}
        </strong>
      );
    } else if (match[4]) {
      out.push(<del key={key}>{renderInline(tok.slice(2, -2), ctx, key)}</del>);
    } else if (match[5] || match[6]) {
      out.push(<em key={key}>{renderInline(tok.slice(1, -1), ctx, key)}</em>);
    } else {
      // Bare URL: punctuation that ends the sentence is not part of the address.
      const trailing = /[.,;:!?]+$/.exec(tok)?.[0] ?? '';
      const url = trailing ? tok.slice(0, -trailing.length) : tok;
      out.push(
        <MarkdownLink key={key} url={url}>
          {url}
        </MarkdownLink>
      );
      if (trailing) out.push(<React.Fragment key={`${key}-p`}>{trailing}</React.Fragment>);
    }
  }
  if (last < line.length) out.push(<React.Fragment key={`${keyPrefix}-t${n}`}>{line.slice(last)}</React.Fragment>);
  return out;
}

type ListKind = 'ul' | 'ol';

interface ListEntry {
  kind: ListKind;
  /** Width of the leading whitespace; an entry indented two or more columns deeper is a child. */
  indent: number;
  text: string;
  idx: number;
}

type Align = 'left' | 'center' | 'right' | undefined;

const HEADING = /^(#{1,6})\s+/;
const BULLET = /^[-*•+]\s+/;
const ORDERED = /^\d+[.)]\s+/;
const TASK = /^\[([ xX])\]\s+/;
const RULE = /^(?:-{3,}|\*{3,}|_{3,})$/;
const QUOTE = /^>\s?/;
const TABLE_SEPARATOR = /^\|?\s*:?-+:?\s*(?:\|\s*:?-+:?\s*)*\|?$/;
const HEADING_TAGS = ['h1', 'h2', 'h3', 'h4', 'h4', 'h4'] as const;

function indentOf(rawLine: string): number {
  let width = 0;
  for (const ch of rawLine) {
    if (ch === ' ') width += 1;
    else if (ch === '\t') width += 4;
    else break;
  }
  return width;
}

/** Cells of one table row; `\|` is a literal pipe, the outer pipes are optional. */
function splitRow(line: string): string[] {
  const cells: string[] = [];
  let current = '';
  const text = line.trim();
  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (ch === '\\' && text[i + 1] === '|') {
      current += '|';
      i++;
    } else if (ch === '|') {
      cells.push(current);
      current = '';
    } else {
      current += ch;
    }
  }
  cells.push(current);
  if (text.startsWith('|')) cells.shift();
  if (text.endsWith('|') && !text.endsWith('\\|')) cells.pop();
  return cells.map((c) => c.trim());
}

function isTableStart(lines: string[], i: number): boolean {
  const header = lines[i]?.trim() ?? '';
  const separator = lines[i + 1]?.trim() ?? '';
  if (!header.includes('|') || !separator.includes('-') || !TABLE_SEPARATOR.test(separator)) return false;
  // `a | b` followed by `---` alone is a paragraph and a rule, not a table.
  return separator.includes('|') || splitRow(header).length === 1;
}

function alignOf(cell: string): Align {
  const left = cell.startsWith(':');
  const right = cell.endsWith(':');
  if (left && right) return 'center';
  if (right) return 'right';
  return left ? 'left' : undefined;
}

function renderList(entries: ListEntry[], ctx: InlineContext, keyPrefix: string): React.ReactNode[] {
  const lists: React.ReactNode[] = [];
  let i = 0;
  while (i < entries.length) {
    const { kind, indent: base } = entries[i];
    const List = kind;
    const items: React.ReactNode[] = [];
    while (i < entries.length && entries[i].kind === kind && entries[i].indent < base + 2) {
      const entry = entries[i++];
      const children: ListEntry[] = [];
      while (i < entries.length && entries[i].indent >= base + 2) children.push(entries[i++]);
      const nested = children.length > 0 ? renderList(children, ctx, `${keyPrefix}-${entry.idx}`) : null;
      const task = TASK.exec(entry.text);
      if (!task) {
        items.push(
          <li key={`li-${entry.idx}`}>
            {renderInline(entry.text, ctx)}
            {nested}
          </li>
        );
        continue;
      }
      const done = task[1] !== ' ';
      items.push(
        <li key={`li-${entry.idx}`} className="md-task" data-done={done ? 'true' : 'false'}>
          <input type="checkbox" checked={done} readOnly disabled aria-label={done ? 'Tamamlandı' : 'Yapılacak'} />{' '}
          {renderInline(entry.text.slice(task[0].length), ctx)}
          {nested}
        </li>
      );
    }
    lists.push(<List key={`${kind}-${keyPrefix}-${entries[i - 1].idx}`}>{items}</List>);
  }
  return lists;
}

function renderBlocks(lines: string[], ctx: InlineContext, keyPrefix: string): React.ReactNode[] {
  const elements: React.ReactNode[] = [];
  let listEntries: ListEntry[] = [];

  const flushList = () => {
    if (listEntries.length === 0) return;
    elements.push(...renderList(listEntries, ctx, keyPrefix));
    listEntries = [];
  };

  for (let idx = 0; idx < lines.length; idx++) {
    const rawLine = lines[idx];
    const trimmed = rawLine.trim();
    const key = `${keyPrefix}-${idx}`;

    if (!trimmed) {
      flushList();
      continue;
    }

    if (isTableStart(lines, idx)) {
      flushList();
      const header = splitRow(lines[idx]);
      const aligns = splitRow(lines[idx + 1]).map(alignOf);
      const rows: string[][] = [];
      let end = idx + 2;
      while (end < lines.length && lines[end].trim() && lines[end].includes('|')) rows.push(splitRow(lines[end++]));
      elements.push(
        <div key={`table-${key}`} className="md-table-wrap">
          <table className="md-table">
            <thead>
              <tr>
                {header.map((cell, c) => (
                  <th key={c} style={{ textAlign: aligns[c] }}>
                    {renderInline(cell, ctx)}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {rows.map((row, r) => (
                <tr key={r}>
                  {header.map((_, c) => (
                    <td key={c} style={{ textAlign: aligns[c] }}>
                      {renderInline(row[c] ?? '', ctx)}
                    </td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      );
      idx = end - 1;
      continue;
    }

    if (QUOTE.test(trimmed)) {
      flushList();
      const quoted: string[] = [];
      let end = idx;
      while (end < lines.length && QUOTE.test(lines[end].trim())) quoted.push(lines[end++].trim().replace(QUOTE, ''));
      elements.push(
        <blockquote key={`quote-${key}`} className="md-quote">
          {renderBlocks(quoted, ctx, `${key}-q`)}
        </blockquote>
      );
      idx = end - 1;
      continue;
    }

    const heading = HEADING.exec(trimmed);
    if (heading) {
      flushList();
      const Tag = HEADING_TAGS[heading[1].length - 1];
      elements.push(<Tag key={`h-${key}`}>{renderInline(trimmed.slice(heading[0].length), ctx)}</Tag>);
      continue;
    }
    if (RULE.test(trimmed)) {
      flushList();
      elements.push(<hr key={`hr-${key}`} />);
      continue;
    }
    if (BULLET.test(trimmed)) {
      listEntries.push({ kind: 'ul', indent: indentOf(rawLine), text: trimmed.replace(BULLET, ''), idx });
      continue;
    }
    if (ORDERED.test(trimmed)) {
      listEntries.push({ kind: 'ol', indent: indentOf(rawLine), text: trimmed.replace(ORDERED, ''), idx });
      continue;
    }
    flushList();
    elements.push(<p key={`p-${key}`}>{renderInline(rawLine, ctx)}</p>);
  }
  flushList();
  return elements;
}

/**
 * Line-based Markdown for assistant prose (fenced code is split off before, see `splitMessageSegments`), also used by
 * the editor's Markdown preview: headings, rules, nested and task lists, tables, block quotes, emphasis and links.
 * It builds React elements only, never HTML strings, so text from the model or from a file cannot inject markup:
 * React escapes everything, and only http(s) / mailto addresses become links.
 */
export const RichMarkdownBlock: React.FC<{
  text: string;
  knownFiles: Set<string>;
  onOpenFile: (relPath: string) => void;
}> = ({ text, knownFiles, onOpenFile }) => {
  const lines = text.replaceAll('[[PLAN_COMPLETE]]', '').replace(/\r\n/g, '\n').split('\n');
  return <div className="md-prose">{renderBlocks(lines, { knownFiles, onOpenFile }, 'b')}</div>;
};
