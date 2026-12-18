import React, { useMemo, useState } from 'react';
import { splitMessageSegments } from '../messageSegments';
import { CollapsibleCodeBlock } from './CollapsibleCodeBlock';

/** A message longer than this (lines or characters) is cut until the user asks for the rest. */
export const USER_MESSAGE_PREVIEW_LINES = 12;
export const USER_MESSAGE_PREVIEW_CHARS = 1200;

/** The first lines of a long text, cut at a line break when one is near. */
function previewOf(text: string): string {
  const byLines = text.split('\n').slice(0, USER_MESSAGE_PREVIEW_LINES).join('\n');
  return byLines.length > USER_MESSAGE_PREVIEW_CHARS ? byLines.slice(0, USER_MESSAGE_PREVIEW_CHARS) : byLines;
}

function isLong(text: string): boolean {
  return text.length > USER_MESSAGE_PREVIEW_CHARS || text.split('\n').length > USER_MESSAGE_PREVIEW_LINES;
}

/**
 * What the user typed, as typed: prose keeps its line breaks and is never read as Markdown, fenced code becomes a
 * code block, and a long message (a pasted log, a whole file) is cut until "Devamını göster".
 */
export const UserMessageBody: React.FC<{ content: string }> = ({ content }) => {
  const [showAll, setShowAll] = useState(false);
  const long = useMemo(() => isLong(content), [content]);
  const shown = long && !showAll ? previewOf(content) : content;
  const segments = useMemo(() => splitMessageSegments(shown), [shown]);

  return (
    <div>
      {segments.map((seg, idx) =>
        seg.type === 'code' ? (
          <CollapsibleCodeBlock key={idx} lang={seg.lang || 'code'} code={seg.text} />
        ) : seg.text.trim() ? (
          <div key={idx} style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>
            {seg.text.replace(/^\n+|\n+$/g, '')}
          </div>
        ) : null
      )}
      {long && (
        <button
          type="button"
          className="work-status-trigger"
          style={{ fontSize: 11.5, marginTop: 4 }}
          aria-expanded={showAll}
          onClick={() => setShowAll((v) => !v)}
        >
          {showAll ? 'Daha az göster' : `Devamını göster (${content.split('\n').length} satır)`}
        </button>
      )}
    </div>
  );
};
