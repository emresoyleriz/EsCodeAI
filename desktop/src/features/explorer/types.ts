import type { WorkspaceNode } from '../../types/api';

export type CreateKind = 'file' | 'folder';

export interface InlineCreateState {
  parentDirRel: string;
  kind: CreateKind;
}

export interface ContextMenuState {
  x: number;
  y: number;
  node: WorkspaceNode;
}

/** Callbacks and shared editing state passed down the explorer tree. */
export interface TreeController {
  activeFilePath: string | null;
  selectedPath: string | null;
  renamingPath: string | null;
  inlineCreate: InlineCreateState | null;
  /** Incremented whenever the user clicks "Collapse All Folders". */
  collapseVersion?: number;
  onSelectNode: (node: WorkspaceNode) => void;
  onOpenContextMenu: (e: React.MouseEvent, node: WorkspaceNode) => void;
  onStartInlineCreate: (parentDirRel: string, kind: CreateKind) => void;
  onCommitInlineCreate: (parentDirRel: string, kind: CreateKind, name: string) => Promise<void>;
  onCancelInlineCreate: () => void;
  onStartRename: (rel: string) => void;
  onCommitRename: (oldRel: string, newName: string) => Promise<void>;
  onCancelRename: () => void;
  onDeletePath: (rel: string) => void;
  onAddPathToChat: (rel: string) => void;
}
