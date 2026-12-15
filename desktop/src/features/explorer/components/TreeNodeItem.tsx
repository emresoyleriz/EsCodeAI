import React, { useEffect, useRef, useState } from 'react';
import { ChevronDown, ChevronRight, Folder, FolderOpen } from 'lucide-react';
import type { WorkspaceNode } from '../../../types/api';
import { isRootNode } from '../roots';
import type { TreeController } from '../types';
import { renderExplorerFileIcon } from './fileIcons';
import { DirectoryRowActions, FileRowActions, InlineCreateRow, RenameInput } from './TreeRowParts';

interface TreeNodeItemProps {
  node: WorkspaceNode;
  depth: number;
  ctl: TreeController;
}

/** Runs an async submit at most once at a time (Enter followed by blur must not submit twice). */
function useSubmitOnce() {
  const submittingRef = useRef(false);
  return async (run: () => Promise<void>) => {
    if (submittingRef.current) return;
    submittingRef.current = true;
    try {
      await run();
    } finally {
      submittingRef.current = false;
    }
  };
}

export const TreeNodeItem: React.FC<TreeNodeItemProps> = ({ node, depth, ctl }) => {
  // The node of a workspace root (or of the single opened folder) has no row: its children start at depth 0.
  const isRoot = isRootNode(node);
  const [expanded, setExpanded] = useState(isRoot);
  const submitOnce = useSubmitOnce();

  useEffect(() => {
    if (ctl.collapseVersion && !isRoot) {
      setExpanded(false);
    }
  }, [ctl.collapseVersion, isRoot]);

  const isRenaming = ctl.renamingPath === node.relativePath && !isRoot;
  const createHere =
    node.isDirectory && ctl.inlineCreate && ctl.inlineCreate.parentDirRel === node.relativePath
      ? ctl.inlineCreate
      : null;

  useEffect(() => {
    if (createHere && !expanded) {
      setExpanded(true);
    }
  }, [createHere, expanded]);

  const submitRename = (draftName: string) => {
    const trimmed = draftName.trim();
    if (!trimmed || trimmed === node.name) {
      ctl.onCancelRename();
      return;
    }
    void submitOnce(() => ctl.onCommitRename(node.relativePath, trimmed));
  };

  const submitCreate = (draft: string) => {
    if (!createHere) return;
    const trimmed = draft.trim();
    if (!trimmed) {
      ctl.onCancelInlineCreate();
      return;
    }
    void submitOnce(() => ctl.onCommitInlineCreate(createHere.parentDirRel, createHere.kind, trimmed));
  };

  const onRowKeyDown = (e: React.KeyboardEvent<HTMLDivElement>, activate: () => void) => {
    if (e.key === 'F2' && !isRenaming) {
      e.preventDefault();
      ctl.onStartRename(node.relativePath);
    } else if ((e.key === 'Enter' || e.key === ' ') && e.target === e.currentTarget) {
      e.preventDefault();
      activate();
    }
  };

  const renameInput = <RenameInput initialName={node.name} onSubmit={submitRename} onCancel={ctl.onCancelRename} />;

  if (node.isDirectory) {
    const isAiFolder = node.name === '.ai';
    const isDirSelected = ctl.selectedPath === node.relativePath && !isRoot;
    const childDepth = isRoot ? 0 : depth + 1;
    const folderColor = isAiFolder ? '#a855f7' : '#e3b341';
    const activateDir = () => {
      ctl.onSelectNode(node);
      if (!isRenaming) setExpanded((e) => !e);
    };

    return (
      <div>
        {!isRoot && (
          <div
            className={`tree-row ${isDirSelected ? 'selected' : ''}`}
            style={{ paddingLeft: 6 + depth * 13 }}
            role="treeitem"
            aria-expanded={expanded}
            aria-selected={isDirSelected}
            tabIndex={0}
            onClick={activateDir}
            onContextMenu={(e) => ctl.onOpenContextMenu(e, node)}
            onKeyDown={(e) => onRowKeyDown(e, activateDir)}
          >
            {expanded ? (
              <ChevronDown size={13} style={{ flexShrink: 0 }} />
            ) : (
              <ChevronRight size={13} style={{ flexShrink: 0 }} />
            )}
            {expanded ? (
              <FolderOpen size={14} color={folderColor} style={{ flexShrink: 0 }} />
            ) : (
              <Folder size={14} color={folderColor} style={{ flexShrink: 0 }} />
            )}

            {isRenaming ? (
              renameInput
            ) : (
              <>
                <span className="tree-name">{node.name}</span>
                {node.hasPendingDiff && <span className="diff-dot" title="Contains pending AI diff" />}
                <DirectoryRowActions node={node} ctl={ctl} />
              </>
            )}
          </div>
        )}

        {(expanded || isRoot) && (
          <div className="tree-children-group" role="group">
            {!isRoot && <span className="tree-indent-guide" style={{ left: 12 + depth * 13 }} />}

            {createHere && (
              <InlineCreateRow
                key={createHere.kind}
                kind={createHere.kind}
                paddingLeft={18 + childDepth * 13}
                onSubmit={submitCreate}
                onCancel={ctl.onCancelInlineCreate}
              />
            )}

            {node.children.map((child) => (
              <TreeNodeItem key={child.relativePath || child.name} node={child} depth={childDepth} ctl={ctl} />
            ))}
          </div>
        )}
      </div>
    );
  }

  const isSelected = ctl.activeFilePath === node.relativePath || ctl.selectedPath === node.relativePath;
  return (
    <div
      className={`tree-row ${isSelected ? 'selected' : ''}`}
      style={{ paddingLeft: 18 + depth * 13 }}
      role="treeitem"
      aria-selected={isSelected}
      tabIndex={0}
      onClick={() => ctl.onSelectNode(node)}
      onContextMenu={(e) => ctl.onOpenContextMenu(e, node)}
      onKeyDown={(e) => onRowKeyDown(e, () => ctl.onSelectNode(node))}
      title={node.relativePath}
    >
      {renderExplorerFileIcon(node.name)}

      {isRenaming ? (
        renameInput
      ) : (
        <>
          <span className="tree-name">{node.name}</span>
          {node.hasPendingDiff && <span className="diff-dot" title="Pending AI diff review" />}
          {node.gitStatus && <span className={`git-badge ${node.gitStatus}`}>{node.gitStatus}</span>}
          <FileRowActions node={node} ctl={ctl} />
        </>
      )}
    </div>
  );
};
