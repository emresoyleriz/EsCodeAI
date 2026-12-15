import React from 'react';
import { ChevronDown, ChevronRight } from 'lucide-react';
import { useDraftState } from '../../../shared/hooks/useDraftState';
import type { GitChangedFile } from '../../../types/api';
import { type ChangeGroup, type SelectModifiers, rowKey } from '../selection';
import { GitFileRow } from './GitFileRow';

export const sectionTitleStyle: React.CSSProperties = {
  fontSize: 11,
  fontWeight: 700,
  color: 'var(--text-muted)'
};

/** What a row's actions apply to: the clicked file, or the whole selection of its list when it is selected. */
export interface RowHandlers {
  isSelected: (key: string) => boolean;
  select: (key: string, mods: SelectModifiers) => void;
  openDiff: (file: GitChangedFile, group: ChangeGroup) => void;
  openMenu: (file: GitChangedFile, group: ChangeGroup, x: number, y: number) => void;
  stage: (file: GitChangedFile) => void;
  unstage: (file: GitChangedFile) => void;
  discard: (file: GitChangedFile) => void;
  stash: (file: GitChangedFile, group: ChangeGroup) => void;
}

interface GitChangeSectionProps {
  group: ChangeGroup;
  title: string;
  files: GitChangedFile[];
  /** Header buttons (Stage All, Discard All, Stash All / Unstage All). */
  actions: React.ReactNode;
  empty?: string;
  handlers: RowHandlers;
}

/** "Staged Changes" or "Changes": a header with its count and bulk actions, then a multi-select list of files. */
export const GitChangeSection: React.FC<GitChangeSectionProps> = ({
  group,
  title,
  files,
  actions,
  empty,
  handlers
}) => {
  const [collapsed, setCollapsed] = useDraftState(`git.sectionCollapsed:${group}`, false);
  const listId = `git-section-${group}`;

  return (
    <div>
      <div className="git-section-header" style={{ display: 'flex', alignItems: 'center', gap: 2, marginBottom: 4 }}>
        <button
          type="button"
          className="git-section-toggle"
          aria-expanded={!collapsed}
          aria-controls={listId}
          onClick={() => setCollapsed((v) => !v)}
          style={{
            ...sectionTitleStyle,
            flex: 1,
            display: 'flex',
            alignItems: 'center',
            gap: 3,
            background: 'none',
            border: 0,
            padding: 0,
            cursor: 'pointer',
            textAlign: 'left'
          }}
        >
          {collapsed ? <ChevronRight size={12} /> : <ChevronDown size={12} />}
          <span>
            {title} ({files.length})
          </span>
        </button>
        {files.length > 0 && actions}
      </div>
      {!collapsed && files.length === 0 && empty && (
        <div id={listId} style={{ fontSize: 12, color: 'var(--text-muted)' }}>
          {empty}
        </div>
      )}
      {!collapsed && files.length > 0 && (
        <div id={listId} role="listbox" aria-multiselectable="true" aria-label={title}>
          {files.map((f) => {
            const key = rowKey(group, f.relativePath);
            return (
              <GitFileRow
                key={key}
                rowKey={key}
                file={f}
                group={group}
                selected={handlers.isSelected(key)}
                onSelect={(mods) => handlers.select(key, mods)}
                onOpenDiff={() => handlers.openDiff(f, group)}
                onContextMenu={(x, y) => handlers.openMenu(f, group, x, y)}
                onStage={() => handlers.stage(f)}
                onUnstage={() => handlers.unstage(f)}
                onDiscard={() => handlers.discard(f)}
                onStash={() => handlers.stash(f, group)}
              />
            );
          })}
        </div>
      )}
    </div>
  );
};
