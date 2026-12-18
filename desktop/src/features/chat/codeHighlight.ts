import { useEffect, useState, useSyncExternalStore } from 'react';

/** Turns source text into highlighted HTML. The text is escaped by the colorizer; nothing else may be passed in. */
export type CodeColorizer = (code: string, languageId: string) => Promise<string>;

let colorizer: CodeColorizer | null = null;
const listeners = new Set<() => void>();

/**
 * Called by the editor's Monaco setup once Monaco is loaded, so the chat does not load a second highlighter (or
 * Monaco itself). Until then, and in tests, code blocks are shown as plain text.
 */
export function registerCodeColorizer(next: CodeColorizer | null): void {
  colorizer = next;
  listeners.forEach((notify) => notify());
}

function subscribe(notify: () => void): () => void {
  listeners.add(notify);
  return () => listeners.delete(notify);
}

/** Fence labels models write, mapped to Monaco language ids. Unknown labels are tried as they are. */
const ALIASES: Record<string, string> = {
  ts: 'typescript',
  tsx: 'typescript',
  js: 'javascript',
  jsx: 'javascript',
  mjs: 'javascript',
  cjs: 'javascript',
  cs: 'csharp',
  'c#': 'csharp',
  py: 'python',
  sh: 'shell',
  bash: 'shell',
  zsh: 'shell',
  console: 'shell',
  ps1: 'powershell',
  pwsh: 'powershell',
  yml: 'yaml',
  md: 'markdown',
  jsonc: 'json',
  rs: 'rust',
  kt: 'kotlin',
  rb: 'ruby',
  'c++': 'cpp',
  htm: 'html',
  docker: 'dockerfile',
  tf: 'hcl'
};

const NOT_CODE = new Set(['', 'code', 'text', 'txt', 'plain', 'plaintext', 'output', 'log']);

/** Highlighting a very large block would stall the chat for little gain. */
const MAX_HIGHLIGHT_CHARS = 120_000;

/** Monaco language id for a fence label, or null when the block is plain text. */
export function languageIdOf(lang: string): string | null {
  const key = lang
    .trim()
    .toLowerCase()
    .split(/[\s{:,]/)[0];
  if (NOT_CODE.has(key)) return null;
  return ALIASES[key] ?? key;
}

/**
 * Highlighted HTML for a code block, or null while it is not available (no colorizer yet, plain text, still
 * streaming, too large, or the colorizer failed); the caller then shows the plain text.
 */
export function useHighlightedCode(code: string, lang: string, enabled: boolean): string | null {
  const active = useSyncExternalStore(
    subscribe,
    () => colorizer,
    () => null
  );
  const [result, setResult] = useState<{ code: string; lang: string; html: string } | null>(null);
  const languageId = languageIdOf(lang);

  useEffect(() => {
    if (!enabled || !active || !languageId || code.length > MAX_HIGHLIGHT_CHARS) return;
    let cancelled = false;
    active(code, languageId)
      .then((html) => {
        if (!cancelled) setResult({ code, lang, html });
      })
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, [enabled, active, code, lang, languageId]);

  return enabled && result && result.code === code && result.lang === lang ? result.html : null;
}
