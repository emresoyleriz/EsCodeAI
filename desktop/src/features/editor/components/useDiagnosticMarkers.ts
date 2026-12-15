import { useEffect } from 'react';
import type * as Monaco from 'monaco-editor';
import { LSP_MARKER_OWNER, toMarkers } from '../../diagnostics/markers';
import { selectFileDiagnostics, useDiagnosticsStore } from '../../diagnostics/store';
import { tryLocate } from '../../explorer/roots';
import { useWorkspaceStore, workspaceRoots } from '../../explorer/store';
import { toMonacoModelPath } from '../language';

export interface MountedMonaco {
  editor: Monaco.editor.IStandaloneCodeEditor;
  monaco: typeof Monaco;
}

/**
 * Shows the language-server diagnostics of the active file as Monaco markers, and keeps them current while
 * the diagnostics, the open roots or the active file change. `activePath` is the file address (the Editor `path`).
 */
export function useDiagnosticMarkers(mounted: MountedMonaco | null, activePath: string | undefined): void {
  useEffect(() => {
    if (!mounted || !activePath) return;
    const { editor, monaco } = mounted;
    const apply = () => {
      // The model of the address, as @monaco-editor/react keys it: independent of when the editor swaps models.
      const model = monaco.editor.getModel(monaco.Uri.parse(toMonacoModelPath(activePath)));
      if (!model || model.isDisposed()) return;
      const loc = tryLocate(workspaceRoots(), activePath);
      const diagnostics = loc ? selectFileDiagnostics(useDiagnosticsStore.getState(), loc.root.path, loc.rel) : [];
      monaco.editor.setModelMarkers(model, LSP_MARKER_OWNER, toMarkers(diagnostics, monaco.MarkerSeverity));
    };
    apply();
    const unsubscribeDiagnostics = useDiagnosticsStore.subscribe((s, prev) => {
      if (s.files !== prev.files) apply();
    });
    const unsubscribeRoots = useWorkspaceStore.subscribe((s, prev) => {
      if (s.roots !== prev.roots || s.workspacePath !== prev.workspacePath) apply();
    });
    const modelChange = editor.onDidChangeModel(apply);
    return () => {
      unsubscribeDiagnostics();
      unsubscribeRoots();
      modelChange.dispose();
    };
  }, [mounted, activePath]);
}
