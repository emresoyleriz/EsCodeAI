import { useEffect, useMemo, useState } from 'react';
import type React from 'react';
import type { WorkspaceNode } from '../../../types/api';
import { useChatStore } from '../../chat/store';
import { useEditorStore } from '../../editor/store';
import { cleanEntryName, joinRelativePath, renamedPath, targetFolderForNode } from '../paths';
import { isMultiRoot } from '../roots';
import { useWorkspaceStore } from '../store';
import type { ContextMenuState, CreateKind, InlineCreateState, TreeController } from '../types';
import { useDraftState } from '../../../shared/hooks/useDraftState';

/** Selection, inline create / rename and context-menu state of the explorer tree. */
export function useExplorerTree() {
  const [selectedPath, setSelectedPath] = useDraftState<string | null>('explorer.selectedPath', null);
  const [selectedFolderRel, setSelectedFolderRel] = useDraftState('explorer.selectedFolderRel', '');
  const [inlineCreate, setInlineCreate] = useState<InlineCreateState | null>(null);
  const [renamingPath, setRenamingPath] = useState<string | null>(null);
  const [ctxMenu, setCtxMenu] = useState<ContextMenuState | null>(null);
  const [collapseVersion, setCollapseVersion] = useState(0);
  const activeFilePath = useEditorStore((s) => s.activeFilePath);
  // With several roots every tree path is a `rootName:relative/path` address.
  const multiRoot = useWorkspaceStore((s) => isMultiRoot(s.roots));

  useEffect(() => {
    if (!ctxMenu) return;
    const close = () => setCtxMenu(null);
    window.addEventListener('click', close);
    window.addEventListener('blur', close);
    return () => {
      window.removeEventListener('click', close);
      window.removeEventListener('blur', close);
    };
  }, [ctxMenu]);

  const controller = useMemo<TreeController>(() => {
    const select = (n: WorkspaceNode) => {
      setSelectedPath(n.relativePath);
      setSelectedFolderRel(targetFolderForNode(n, multiRoot));
    };
    return {
      activeFilePath,
      selectedPath,
      renamingPath,
      inlineCreate,
      collapseVersion,
      onSelectNode: (n) => {
        select(n);
        if (!n.isDirectory) void useEditorStore.getState().openFile(n.relativePath);
      },
      onOpenContextMenu: (e: React.MouseEvent, n) => {
        e.preventDefault();
        e.stopPropagation();
        select(n);
        setCtxMenu({
          x: Math.min(e.clientX, window.innerWidth - 210),
          y: Math.min(e.clientY, window.innerHeight - 230),
          node: n
        });
      },
      onStartInlineCreate: (parentDirRel, kind) => setInlineCreate({ parentDirRel, kind }),
      onCommitInlineCreate: async (parentDirRel, kind, name) => {
        const cleanName = cleanEntryName(name);
        setInlineCreate(null);
        if (!cleanName) return;
        const fullRel = joinRelativePath(parentDirRel, cleanName, multiRoot);
        const workspace = useWorkspaceStore.getState();
        await (kind === 'file' ? workspace.createFile(fullRel) : workspace.createFolder(fullRel));
      },
      onCancelInlineCreate: () => setInlineCreate(null),
      onStartRename: (rel) => setRenamingPath(rel),
      onCommitRename: async (oldRel, newName) => {
        setRenamingPath(null);
        const nextRel = renamedPath(oldRel, newName, multiRoot);
        if (nextRel) await useWorkspaceStore.getState().renamePath(oldRel, nextRel);
      },
      onCancelRename: () => setRenamingPath(null),
      onDeletePath: (rel) => void useWorkspaceStore.getState().deletePath(rel),
      onAddPathToChat: (rel) => useChatStore.getState().insertIntoPrompt(`@${rel} `)
    };
  }, [
    activeFilePath,
    selectedPath,
    renamingPath,
    inlineCreate,
    collapseVersion,
    setSelectedPath,
    setSelectedFolderRel,
    multiRoot
  ]);

  return {
    controller,
    multiRoot,
    selectedFolderRel,
    ctxMenu,
    collapseAll: () => setCollapseVersion((v) => v + 1),
    closeContextMenu: () => setCtxMenu(null),
    openRootContextMenu: (e: React.MouseEvent, root: WorkspaceNode) => {
      e.preventDefault();
      setCtxMenu({ x: e.clientX, y: e.clientY, node: root });
    },
    clearSelection: () => {
      setSelectedPath(null);
      setSelectedFolderRel('');
    },
    startCreate: (parentDirRel: string, kind: CreateKind) => setInlineCreate({ parentDirRel, kind }),
    startRename: (rel: string) => setRenamingPath(rel)
  };
}
