import React, { useState } from 'react';
import { Archive, Download, MoreHorizontal, Plus, RefreshCw, RotateCcw, Upload } from 'lucide-react';
import type { GitRootStatus } from '../../../types/api';
import { useGitBulkStore } from '../bulkStore';
import { useGitStore } from '../store';
import { GitDiscardDialog } from './GitDiscardDialog';

export const GitSyncActions: React.FC<{ repo: GitRootStatus }> = ({ repo }) => {
  const git = useGitStore.getState();
  const bulk = useGitBulkStore.getState();
  const root = repo.rootPath;
  const [menuOpen, setMenuOpen] = useState(false);
  const [confirmDiscardAll, setConfirmDiscardAll] = useState(false);
  const unstaged = repo.changes.filter((c) => !c.isStaged || c.workTreeStatus.trim() !== '');

  return (
    <div style={{ position: 'relative', display: 'flex', alignItems: 'center', gap: 4 }}>
      <button
        type="button"
        className="btn"
        style={{ flex: 1, fontSize: 11, padding: '4px 6px' }}
        onClick={() => void git.fetch(root)}
        title="Uzak depoyu güncelle (git fetch)"
        aria-label="Fetch"
      >
        <RefreshCw size={11} /> Fetch
      </button>
      <button
        type="button"
        className="btn"
        style={{ flex: 1, fontSize: 11, padding: '4px 6px' }}
        onClick={() => void git.pull(root)}
        title="Uzak depodan çek (git pull)"
      >
        <Download size={11} /> Pull{repo.behind > 0 ? ` ↓${repo.behind}` : ''}
      </button>
      <button
        type="button"
        className="btn"
        style={{ flex: 1, fontSize: 11, padding: '4px 6px' }}
        onClick={() => void git.push(root)}
        title="Uzak depoya gönder (git push)"
      >
        <Upload size={11} /> Push{repo.ahead > 0 ? ` ↑${repo.ahead}` : ''}
      </button>
      <button
        type="button"
        className="icon-btn"
        style={{ padding: '4px 6px' }}
        onClick={() => setMenuOpen((v) => !v)}
        title="Diğer Git İşlemleri (Stage All, Discard All, Stash, Pop)"
        aria-label="More Git Actions"
        aria-expanded={menuOpen}
      >
        <MoreHorizontal size={14} />
      </button>

      {menuOpen && (
        <div
          role="menu"
          tabIndex={-1}
          className="context-menu"
          style={{ position: 'absolute', right: 0, top: '100%', marginTop: 4, minWidth: 190, zIndex: 30 }}
          onMouseLeave={() => setMenuOpen(false)}
        >
          <button
            type="button"
            role="menuitem"
            className="context-menu-item"
            onClick={() => {
              setMenuOpen(false);
              void git.stageAll(root);
            }}
          >
            <Plus size={12} /> Stage All Changes
          </button>
          <button
            type="button"
            role="menuitem"
            className="context-menu-item"
            disabled={unstaged.length === 0}
            onClick={() => {
              setMenuOpen(false);
              setConfirmDiscardAll(true);
            }}
          >
            <RotateCcw size={12} /> Discard All Changes
          </button>
          <div style={{ height: 1, background: 'var(--border-subtle)', margin: '3px 0' }} />
          <button
            type="button"
            role="menuitem"
            className="context-menu-item"
            onClick={() => {
              setMenuOpen(false);
              void git.stash(root);
            }}
          >
            <Archive size={12} /> Stash Changes
          </button>
          <button
            type="button"
            role="menuitem"
            className="context-menu-item"
            onClick={() => {
              setMenuOpen(false);
              void git.stashPop(root);
            }}
          >
            <Archive size={12} /> Pop Latest Stash
          </button>
        </div>
      )}

      {confirmDiscardAll && (
        <GitDiscardDialog
          files={unstaged}
          all
          onConfirm={(paths, deleteUntracked) => bulk.discardPaths(paths, deleteUntracked, root)}
          onClose={() => setConfirmDiscardAll(false)}
        />
      )}
    </div>
  );
};
