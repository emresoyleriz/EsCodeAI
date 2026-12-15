import React from 'react';
import { ChevronDown, ChevronRight } from 'lucide-react';
import { useDraftState } from '../../../shared/hooks/useDraftState';
import type { GitRootStatus } from '../../../types/api';
import { sectionTitleStyle } from './GitChangeSection';

export const GitRecentCommits: React.FC<{ repo: GitRootStatus }> = ({ repo }) => {
  const [collapsed, setCollapsed] = useDraftState(`git.recentCommitsCollapsed:${repo.rootId || repo.rootPath}`, false);
  const bodyId = `git-recent-commits-${repo.rootId || 'single'}`;

  if (repo.recentCommits.length === 0) return null;

  return (
    <div>
      <button
        type="button"
        className="git-section-toggle"
        aria-expanded={!collapsed}
        aria-controls={bodyId}
        onClick={() => setCollapsed((v) => !v)}
        style={{
          ...sectionTitleStyle,
          display: 'flex',
          alignItems: 'center',
          gap: 3,
          background: 'none',
          border: 0,
          padding: 0,
          cursor: 'pointer'
        }}
      >
        {collapsed ? <ChevronRight size={12} /> : <ChevronDown size={12} />}
        RECENT COMMITS ({repo.recentCommits.length})
      </button>
      {!collapsed && (
        <div id={bodyId} style={{ marginTop: 4, display: 'flex', flexDirection: 'column', gap: 4, maxHeight: 220, overflowY: 'auto' }}>
          {repo.recentCommits.slice(0, 10).map((c) => (
            <div key={c.hash} className="tool-pill" style={{ padding: '4px 7px' }}>
              <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 10.5, color: 'var(--accent)' }}>
                <span>{c.hash}</span>
                <span>{c.relativeDate}</span>
              </div>
              <div style={{ fontSize: 11.5, color: 'var(--text-primary)' }}>{c.message}</div>
            </div>
          ))}
        </div>
      )}
    </div>
  );
};
