import React from 'react';
import { Archive, Folder, Minus, Plus, RotateCcw } from 'lucide-react';
import type { GitChangedFile } from '../../../types/api';
import { renderExplorerFileIcon } from '../../explorer/components/fileIcons';
import type { ChangeGroup, SelectModifiers } from '../selection';

interface GitFileRowProps {
  file: GitChangedFile;
  group: ChangeGroup;
  rowKey: string;
  selected: boolean;
  onSelect: (mods: SelectModifiers) => void;
  onOpenDiff: () => void;
  onContextMenu: (x: number, y: number) => void;
  /** Inline actions; each applies to the whole selection when this row is part of it. */
  onStage: () => void;
  onUnstage: () => void;
  onDiscard: () => void;
  onStash: () => void;
}

/** Moves focus to the previous/next file row of the same Git panel. */
function focusSibling(row: HTMLElement, step: 1 | -1) {
  const rows = Array.from(row.closest('.git-change-lists')?.querySelectorAll<HTMLElement>('[role="option"]') ?? []);
  rows[rows.indexOf(row) + step]?.focus();
}

/**
 * One changed file. Click: select it and open its diff; Ctrl/Cmd+click: add/remove; Shift+click: range.
 * Keyboard: Enter opens the diff, Space toggles the selection (Shift+Space: range), arrows move, Shift+F10 / the
 * context-menu key opens the menu.
 */
export const GitFileRow: React.FC<GitFileRowProps> = ({
  file,
  group,
  rowKey,
  selected,
  onSelect,
  onOpenDiff,
  onContextMenu,
  onStage,
  onUnstage,
  onDiscard,
  onStash
}) => {
  const inline = (label: string, icon: React.ReactNode, action: () => void) => (
    <button
      className="icon-btn"
      title={label}
      aria-label={label}
      onClick={(e) => {
        e.stopPropagation();
        action();
      }}
    >
      {icon}
    </button>
  );

  return (
    <div
      role="option"
      aria-selected={selected}
      tabIndex={0}
      data-row-key={rowKey}
      className={`tree-row${selected ? ' selected' : ''}`}
      onClick={(e) => {
        const toggle = e.ctrlKey || e.metaKey;
        onSelect({ toggle, range: e.shiftKey });
        if (!toggle && !e.shiftKey) onOpenDiff();
      }}
      onContextMenu={(e) => {
        e.preventDefault();
        onContextMenu(e.clientX, e.clientY);
      }}
      onKeyDown={(e) => {
        if (e.target !== e.currentTarget) return;
        const row = e.currentTarget;
        if (e.key === 'Enter') {
          e.preventDefault();
          onSelect({ toggle: false, range: false });
          onOpenDiff();
        } else if (e.key === ' ') {
          e.preventDefault();
          onSelect({ toggle: !e.shiftKey, range: e.shiftKey });
        } else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
          e.preventDefault();
          focusSibling(row, e.key === 'ArrowDown' ? 1 : -1);
        } else if (e.key === 'ContextMenu' || (e.key === 'F10' && e.shiftKey)) {
          e.preventDefault();
          const rect = row.getBoundingClientRect();
          onContextMenu(rect.left + 16, rect.bottom);
        }
      }}
    >
      <span className={`git-badge ${file.displayStatus}`}>
        {file.displayStatus === '??' ? 'U' : file.displayStatus}
      </span>
      {file.relativePath.endsWith('/') ? (
        <Folder size={13} color="#e3b341" style={{ flexShrink: 0 }} />
      ) : (
        renderExplorerFileIcon(file.relativePath)
      )}
      <span className="tree-name">{file.relativePath}</span>
      {group === 'staged' ? (
        inline('Unstage', <Minus size={12} />, onUnstage)
      ) : (
        <>
          {inline('Stash', <Archive size={11} />, onStash)}
          {inline('Discard changes', <RotateCcw size={11} />, onDiscard)}
          {inline('Stage', <Plus size={12} />, onStage)}
        </>
      )}
    </div>
  );
};
