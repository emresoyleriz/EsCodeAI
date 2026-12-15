import React from 'react';
import { splitMessageSegments } from '../messageSegments';
import { CollapsibleCodeBlock } from './CollapsibleCodeBlock';
import { MermaidBlock } from './MermaidBlock';
import { RichMarkdownBlock } from './RichMarkdownBlock';

export const MessageContentRenderer: React.FC<{
  content: string;
  isLive?: boolean;
  knownFiles: Set<string>;
  onOpenFile: (relPath: string) => void;
  onApplyCode?: (code: string) => void;
  /** Code blocks start expanded (documents) instead of collapsed (chat answers). */
  expandCode?: boolean;
}> = ({ content, isLive, knownFiles, onOpenFile, onApplyCode, expandCode }) => {
  if (!content) return null;

  const segments = splitMessageSegments(content);

  return (
    <div>
      {segments.map((seg, idx) => {
        if (seg.type === 'code') {
          if ((seg.lang ?? '').toLowerCase() === 'mermaid' && !(isLive && seg.unclosed)) {
            return <MermaidBlock key={idx} code={seg.text} />;
          }
          return (
            <CollapsibleCodeBlock
              key={idx}
              lang={seg.lang || 'code'}
              code={seg.text}
              streaming={Boolean(isLive && seg.unclosed)}
              onApplyCode={onApplyCode}
              defaultExpanded={expandCode}
            />
          );
        }
        if (!seg.text.trim()) return null;
        return <RichMarkdownBlock key={idx} text={seg.text} knownFiles={knownFiles} onOpenFile={onOpenFile} />;
      })}
    </div>
  );
};
