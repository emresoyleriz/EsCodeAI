import React, { useState } from 'react';
import { ChevronDown, ChevronRight, CopyMinus, FilePlus, FolderInput, FolderOpen, FolderPlus, RefreshCw } from 'lucide-react';
import { SidebarPanel } from '../../../shared/ui/SidebarPanel';
import { useExplorerTree } from '../hooks/useExplorerTree';
import { useWorkspaceStore } from '../store';
import { CodeIndexPanel } from '../../codeIndex/components/CodeIndexPanel';
import { useGitStore } from '../../git/store';
import { ExplorerContextMenu } from './ExplorerContextMenu';
import { RootSection } from './RootSection';
import { TreeNodeItem } from './TreeNodeItem';

export const ExplorerPanel: React.FC = () => {
  const workspacePath = useWorkspaceStore((s) => s.workspacePath);
  const tree = useWorkspaceStore((s) => s.tree);
  const openFolderPicker = useWorkspaceStore((s) => s.openFolderPicker);
  const refresh = useWorkspaceStore((s) => s.refresh);
  const addFolderPicker = useWorkspaceStore((s) => s.addFolderPicker);
  const removeRoot = useWorkspaceStore((s) => s.removeRoot);
  const repos = useGitStore((s) => s.repos);
  const explorer = useExplorerTree();
  const { controller, multiRoot, ctxMenu } = explorer;
  const [singleRootCollapsed, setSingleRootCollapsed] = useState(false);
  // With several roots a new entry needs a root: the selected folder, or else the first root.
  const firstRootFolder = multiRoot ? (tree?.children[0]?.relativePath ?? '') : '';
  const selectedFolderRel = explorer.selectedFolderRel || firstRootFolder;
  const singleRootName = tree?.name || workspacePath.split(/[\\/]/).filter(Boolean).pop() || workspacePath;

  return (
    <SidebarPanel
      title="Explorer"
      headerActions={
        <>
          <button
            className="icon-btn"
            title={selectedFolderRel ? `New File in '${selectedFolderRel}'` : 'New File'}
            aria-label={selectedFolderRel ? `New File in '${selectedFolderRel}'` : 'New File'}
            onClick={() => explorer.startCreate(selectedFolderRel, 'file')}
          >
            <FilePlus size={14} />
          </button>
          <button
            className="icon-btn"
            title={selectedFolderRel ? `New Folder in '${selectedFolderRel}'` : 'New Folder'}
            aria-label={selectedFolderRel ? `New Folder in '${selectedFolderRel}'` : 'New Folder'}
            onClick={() => explorer.startCreate(selectedFolderRel, 'folder')}
          >
            <FolderPlus size={14} />
          </button>
          <button
            className="icon-btn"
            title="Open Workspace Folder"
            aria-label="Open Workspace Folder"
            onClick={openFolderPicker}
          >
            <FolderOpen size={14} />
          </button>
          {workspacePath && (
            <button
              className="icon-btn"
              title="Workspace'e klasör ekle"
              aria-label="Workspace'e klasör ekle"
              onClick={() => void addFolderPicker()}
            >
              <FolderInput size={14} />
            </button>
          )}
          <button className="icon-btn" title="Refresh" aria-label="Refresh" onClick={() => void refresh()}>
            <RefreshCw size={14} />
          </button>
          {workspacePath && (
            <button
              className="icon-btn"
              title="Tüm Klasörleri Kapat (Collapse All)"
              aria-label="Tüm Klasörleri Kapat"
              onClick={explorer.collapseAll}
            >
              <CopyMinus size={14} />
            </button>
          )}
        </>
      }
    >
      <div
        className="sidebar-body"
        role="tree"
        tabIndex={-1}
        aria-label="Workspace files"
        onClick={(e) => {
          if (e.target === e.currentTarget) explorer.clearSelection();
        }}
        onKeyDown={(e) => {
          if (e.key === 'Escape' && e.target === e.currentTarget) explorer.clearSelection();
        }}
        onContextMenu={(e) => {
          if (e.target === e.currentTarget && tree && !multiRoot) explorer.openRootContextMenu(e, tree);
        }}
      >
        {!workspacePath ? (
          <div style={{ padding: 14, color: 'var(--text-muted)', textAlign: 'center' }}>
            <p>No workspace opened.</p>
            <button className="btn btn-primary" onClick={openFolderPicker}>
              <FolderOpen size={13} /> Open Folder
            </button>
          </div>
        ) : tree && multiRoot ? (
          tree.children.map((root) => (
            <RootSection
              key={root.rootId ?? root.name}
              node={root}
              repo={repos.find((r) => r.rootId === root.rootId)}
              ctl={controller}
              onRemove={(rootId) => void removeRoot(rootId)}
            />
          ))
        ) : tree ? (
          <section className="root-section" aria-label={`Project ${singleRootName}`}>
            <div className="root-section-header" onContextMenu={(e) => explorer.openRootContextMenu(e, tree)}>
              <button
                type="button"
                className="root-section-toggle"
                aria-expanded={!singleRootCollapsed}
                title={workspacePath}
                onClick={() => setSingleRootCollapsed((v) => !v)}
              >
                {singleRootCollapsed ? <ChevronRight size={13} /> : <ChevronDown size={13} />}
                <span className="root-section-name">{singleRootName}</span>
                {tree.hasPendingDiff && <span className="diff-dot" title="Contains pending AI diff" />}
              </button>
              <button
                type="button"
                className="tree-action-btn"
                title="Yeni Dosya"
                aria-label="Kök klasörde yeni dosya"
                onClick={() => {
                  setSingleRootCollapsed(false);
                  explorer.startCreate('', 'file');
                }}
              >
                <FilePlus size={12} />
              </button>
              <button
                type="button"
                className="tree-action-btn"
                title="Yeni Klasör"
                aria-label="Kök klasörde yeni klasör"
                onClick={() => {
                  setSingleRootCollapsed(false);
                  explorer.startCreate('', 'folder');
                }}
              >
                <FolderPlus size={12} />
              </button>
              <button
                type="button"
                className="tree-action-btn"
                title="Tüm Klasörleri Kapat"
                aria-label="Kök klasördeki tüm alt klasörleri kapat"
                onClick={explorer.collapseAll}
              >
                <CopyMinus size={12} />
              </button>
            </div>
            {!singleRootCollapsed && <TreeNodeItem node={tree} depth={0} ctl={controller} />}
          </section>
        ) : (
          <div style={{ padding: 12, color: 'var(--text-muted)' }}>Loading workspace tree...</div>
        )}
      </div>

      {workspacePath && <CodeIndexPanel />}

      {ctxMenu && (
        <ExplorerContextMenu
          menu={ctxMenu}
          onClose={explorer.closeContextMenu}
          onCreate={explorer.startCreate}
          onAddPathToChat={controller.onAddPathToChat}
          onRename={explorer.startRename}
          onDeletePath={controller.onDeletePath}
          multiRoot={multiRoot}
          onRemoveRoot={multiRoot ? (rootId) => void removeRoot(rootId) : undefined}
        />
      )}
    </SidebarPanel>
  );
};
