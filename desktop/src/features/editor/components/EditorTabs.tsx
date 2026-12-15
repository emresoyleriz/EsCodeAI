import React from 'react';
import { FileDiff, X } from 'lucide-react';
import { renderExplorerFileIcon } from '../../explorer/components/fileIcons';
import { useWorkspaceRoots } from '../../explorer/store';
import { useEditorStore } from '../store';
import { tabLabels } from '../tabLabels';

/** Multi-tab bar of open files plus the transient diff tab. */
export const EditorTabs: React.FC = () => {
  const openFiles = useEditorStore((s) => s.openFiles);
  const activeFilePath = useEditorStore((s) => s.activeFilePath);
  const activeDiffView = useEditorStore((s) => s.activeDiffView);
  const editor = useEditorStore.getState();
  const roots = useWorkspaceRoots();
  const labels = tabLabels(
    openFiles.map((f) => f.relativePath),
    roots
  );
  const selectTab = (path: string) => {
    editor.closeDiffView();
    editor.selectTab(path);
  };

  return (
    <div className="editor-tabs">
      {openFiles.map((f) => {
        const isDirty = f.content !== f.savedContent;
        const isActive = !activeDiffView && f.relativePath === activeFilePath;
        const label = labels.get(f.relativePath);
        const baseName = label?.name ?? f.relativePath;
        return (
          <div
            key={f.relativePath}
            className={`editor-tab ${isActive ? 'active' : ''}`}
            role="tab"
            aria-selected={isActive}
            tabIndex={0}
            onClick={() => selectTab(f.relativePath)}
            onKeyDown={(e) => {
              if (e.target === e.currentTarget && (e.key === 'Enter' || e.key === ' ')) {
                e.preventDefault();
                selectTab(f.relativePath);
              }
            }}
            title={f.relativePath}
          >
            {renderExplorerFileIcon(baseName)}
            <span>{baseName}</span>
            {label?.rootName && <span className="editor-tab-root">{label.rootName}</span>}
            {isDirty && <span style={{ color: 'var(--warning)', fontWeight: 700 }}>●</span>}
            <button
              className="icon-btn"
              style={{ padding: 1 }}
              aria-label={`Close ${label?.rootName ? `${baseName} (${label.rootName})` : baseName}`}
              onClick={(e) => {
                e.stopPropagation();
                editor.closeTab(f.relativePath);
              }}
            >
              <X size={12} />
            </button>
          </div>
        );
      })}

      {activeDiffView && (
        <div className="editor-tab active">
          <FileDiff size={13} color="var(--accent)" />
          <span>Diff: {activeDiffView.title}</span>
          <button
            className="icon-btn"
            style={{ padding: 1 }}
            aria-label="Close diff view"
            onClick={editor.closeDiffView}
          >
            <X size={12} />
          </button>
        </div>
      )}
    </div>
  );
};
