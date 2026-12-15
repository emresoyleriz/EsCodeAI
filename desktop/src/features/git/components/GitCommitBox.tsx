import React, { useState } from 'react';
import type { GitRootStatus } from '../../../types/api';
import { useGitStore } from '../store';
import { ChevronDown, GitCommit, Sparkles } from 'lucide-react';
import { GitRemoteBox } from './GitRemoteBox';
import { GitSyncActions } from './GitSyncActions';
import { useDraftState } from '../../../shared/hooks/useDraftState';

export const GitCommitBox: React.FC<{ repo: GitRootStatus }> = ({ repo }) => {
  const git = useGitStore.getState();
  const [commitMessage, setCommitMessage] = useDraftState(`git.commitMessage:${repo.rootId}`, '');
  const [generatingCommit, setGeneratingCommit] = useState(false);
  const [commitMenuOpen, setCommitMenuOpen] = useState(false);
  const branch = repo.branch || 'HEAD';
  const canCommit = Boolean(commitMessage.trim());

  const runCommit = async (after?: 'push' | 'sync') => {
    const msg = commitMessage.trim();
    if (!msg) return;
    setCommitMenuOpen(false);
    await git.commit(msg, repo.rootPath);
    setCommitMessage('');
    if (after === 'push') {
      await git.push(repo.rootPath);
    } else if (after === 'sync') {
      await git.pull(repo.rootPath);
      await git.push(repo.rootPath);
    }
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
      <div style={{ position: 'relative' }}>
        <textarea
          className="input-field"
          rows={2}
          style={{ width: '100%', boxSizing: 'border-box', paddingRight: 28, resize: 'vertical' }}
          aria-label={`Commit message for ${repo.rootName}`}
          placeholder={`Message (Ctrl+Enter to commit on "${branch}")`}
          value={commitMessage}
          onChange={(e) => setCommitMessage(e.target.value)}
          onKeyDown={(e) => {
            if ((e.ctrlKey || e.metaKey) && e.key === 'Enter' && canCommit) {
              e.preventDefault();
              void runCommit();
            }
          }}
        />
        <button
          type="button"
          className="icon-btn"
          style={{ position: 'absolute', right: 4, bottom: 4 }}
          disabled={generatingCommit}
          title="Generate commit message with AI"
          aria-label="AI Message"
          onClick={async () => {
            setGeneratingCommit(true);
            try {
              const msg = await git.generateCommitMessage(repo.rootPath);
              setCommitMessage(msg);
            } finally {
              setGeneratingCommit(false);
            }
          }}
        >
          <Sparkles size={13} color="var(--purple)" />
        </button>
      </div>

      <div style={{ position: 'relative', display: 'flex' }}>
        <button
          type="button"
          className="btn btn-primary"
          style={{ flex: 1, borderTopRightRadius: 0, borderBottomRightRadius: 0 }}
          disabled={!canCommit}
          onClick={() => void runCommit()}
        >
          <GitCommit size={13} /> Commit
        </button>
        <button
          type="button"
          className="btn btn-primary"
          style={{
            padding: '0 7px',
            borderTopLeftRadius: 0,
            borderBottomLeftRadius: 0,
            borderLeft: '1px solid rgba(255,255,255,0.2)'
          }}
          disabled={!canCommit}
          aria-label="Commit actions"
          aria-expanded={commitMenuOpen}
          onClick={() => setCommitMenuOpen((v) => !v)}
        >
          <ChevronDown size={13} />
        </button>

        {commitMenuOpen && (
          <div
            role="menu"
            tabIndex={-1}
            className="context-menu"
            style={{ position: 'absolute', right: 0, top: '100%', marginTop: 4, minWidth: 185, zIndex: 30 }}
            onMouseLeave={() => setCommitMenuOpen(false)}
          >
            <button type="button" role="menuitem" className="context-menu-item" onClick={() => void runCommit()}>
              Commit
            </button>
            <button type="button" role="menuitem" className="context-menu-item" onClick={() => void runCommit('push')}>
              Commit &amp; Push
            </button>
            <button type="button" role="menuitem" className="context-menu-item" onClick={() => void runCommit('sync')}>
              Commit &amp; Sync
            </button>
          </div>
        )}
      </div>

      <GitSyncActions repo={repo} />
      <GitRemoteBox repo={repo} />
    </div>
  );
};
