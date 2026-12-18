import React, { useMemo, useState } from 'react';
import { Check, ChevronDown, ChevronRight, Code2, Copy } from 'lucide-react';
import { pressable } from '../../../shared/helpers/a11y';
import { useHighlightedCode } from '../codeHighlight';

/** Finished blocks up to this many lines are shown open; longer ones start closed. */
export const SHORT_BLOCK_LINES = 15;

/** Code block with syntax colours: short ones open, long ones closed so they never flood the chat. */
export const CollapsibleCodeBlock: React.FC<{
  lang: string;
  code: string;
  streaming?: boolean;
  /** Without it there is no Apply button (the editor's Markdown preview has nothing to apply the code to). */
  onApplyCode?: (code: string) => void;
  defaultExpanded?: boolean;
}> = ({ lang, code, streaming, onApplyCode, defaultExpanded = false }) => {
  // Until the user toggles it: documents are open, short finished blocks are open, long or streaming ones closed.
  const [toggled, setToggled] = useState<boolean | null>(null);
  const [copied, setCopied] = useState(false);
  const lineCount = useMemo(() => Math.max(1, code.replace(/\n$/, '').split('\n').length), [code]);
  const expanded = toggled ?? (defaultExpanded || (!streaming && lineCount <= SHORT_BLOCK_LINES));
  const setExpanded = (next: (open: boolean) => boolean) => setToggled(next(expanded));
  const highlighted = useHighlightedCode(code, lang, expanded && !streaming);

  return (
    <div className="code-block-wrap">
      <div className="code-block-head" {...pressable(() => setExpanded((v) => !v))}>
        <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
          {expanded ? <ChevronDown size={13} /> : <ChevronRight size={13} />}
          <Code2 size={13} color="#4da3ff" />
          <span style={{ fontWeight: 600, color: '#e4e4e7' }}>{lang || 'code'}</span>
          <span style={{ fontSize: 11, color: '#71717a' }}>
            · {lineCount} satır {streaming ? '(yazılıyor...)' : ''}
          </span>
        </div>

        <div style={{ display: 'flex', gap: 6 }} role="presentation" onClick={(e) => e.stopPropagation()}>
          <button
            className="icon-btn"
            style={{ fontSize: 11, gap: 3, padding: '2px 6px' }}
            onClick={() => {
              navigator.clipboard.writeText(code);
              setCopied(true);
              setTimeout(() => setCopied(false), 1400);
            }}
          >
            {copied ? <Check size={11} color="var(--success)" /> : <Copy size={11} />}
            {copied ? 'Copied' : 'Copy'}
          </button>
          {onApplyCode && (
            <button
              className="icon-btn"
              style={{ fontSize: 11, gap: 3, padding: '2px 6px', color: '#4da3ff' }}
              onClick={() => onApplyCode(code)}
            >
              Apply
            </button>
          )}
        </div>
      </div>
      {expanded &&
        (highlighted ? (
          // Monaco's colorizer escapes the source text and only adds <span class="mtkN"> / <br/> around it.
          <pre className="code-block-pre" data-highlighted="true" dangerouslySetInnerHTML={{ __html: highlighted }} />
        ) : (
          <pre className="code-block-pre">{code}</pre>
        ))}
    </div>
  );
};
