import React, { useEffect, useRef, useState } from 'react';
import Editor, { DiffEditor, type OnMount } from '@monaco-editor/react';
import type { editor as MonacoEditor } from 'monaco-editor';
import '../monacoSetup';
import { useWorkspaceStore } from '../../explorer/store';
import { inlineCompletionController, inlineCompletionEnvironment } from '../inlineCompletion/instance';
import { ensureInlineCompletionsRegistered, noteModelEdit } from '../inlineCompletion/provider';
import { detectLanguage, toMonacoModelPath } from '../language';
import { useEditorStore } from '../store';
import { pickDefinitionHit, samePath } from '../symbolSearch';
import type { DiffView, EditorSelection, OpenEditorFile, SymbolReferences } from '../types';
import { useDiagnosticMarkers } from './useDiagnosticMarkers';
import type { MountedMonaco } from './useDiagnosticMarkers';

const FONT_FAMILY = 'Cascadia Code, JetBrains Mono, Consolas, monospace';

export interface MonacoViewportProps {
  theme: 'dark' | 'light';
  activeFile: OpenEditorFile | null;
  activeDiffView: DiffView | null;
  sideBySideDiff: boolean;
  /** Must be referentially stable: it is captured once when the editor mounts. */
  onSelectionChange: (selection: EditorSelection) => void;
  onToggleInlineBar: () => void;
  onShowReferences: (refs: SymbolReferences) => void;
}

function wordAtCursor(ed: MonacoEditor.IStandaloneCodeEditor): string | undefined {
  const pos = ed.getPosition();
  const model = ed.getModel();
  if (!pos || !model) return undefined;
  return model.getWordAtPosition(pos)?.word;
}

/** Monaco code editor / diff editor. Loaded lazily so Monaco stays out of the main bundle. */
const MonacoViewport: React.FC<MonacoViewportProps> = ({
  theme,
  activeFile,
  activeDiffView,
  sideBySideDiff,
  onSelectionChange,
  onToggleInlineBar,
  onShowReferences
}) => {
  const editorRef = useRef<MonacoEditor.IStandaloneCodeEditor | null>(null);
  const jumpToLine = useEditorStore((s) => s.jumpToLine);
  const monacoTheme = theme === 'light' ? 'light' : 'vs-dark';
  const activePath = activeFile?.relativePath;
  const [mounted, setMounted] = useState<MountedMonaco | null>(null);
  useDiagnosticMarkers(mounted, activePath);

  useEffect(() => {
    const ed = editorRef.current;
    if (!jumpToLine || !ed || !activePath) return;
    if (samePath(jumpToLine.path, activePath)) {
      ed.revealLineInCenter(jumpToLine.line);
      ed.setPosition({ lineNumber: jumpToLine.line, column: 1 });
      ed.focus();
    }
  }, [jumpToLine, activePath]);

  const goToDefinition = async (ed: MonacoEditor.IStandaloneCodeEditor) => {
    const word = wordAtCursor(ed);
    if (!word) return;
    const best = pickDefinitionHit(await useWorkspaceStore.getState().searchCode(word), word);
    if (best) await useEditorStore.getState().openFile(best.relativePath, best.lineNumber);
  };

  const findAllReferences = async (ed: MonacoEditor.IStandaloneCodeEditor) => {
    const word = wordAtCursor(ed);
    if (!word) return;
    onShowReferences({ symbol: word, hits: await useWorkspaceStore.getState().searchCode(word) });
  };

  const handleMount: OnMount = (editor, monaco) => {
    editorRef.current = editor;
    setMounted({ editor, monaco });
    // Ghost-text completion: Tab accepts, Esc dismisses (and aborts the request), Ctrl/Cmd+→ accepts a word.
    ensureInlineCompletionsRegistered(monaco, inlineCompletionController, inlineCompletionEnvironment);
    editor.onDidChangeModelContent((e) => {
      const model = editor.getModel();
      if (model) noteModelEdit(model, e);
    });
    editor.onKeyDown((e) => {
      if (e.keyCode === monaco.KeyCode.Escape) inlineCompletionController.dismiss();
    });
    editor.onDidBlurEditorText(() => inlineCompletionController.dismiss());
    editor.onDidChangeCursorSelection(() => {
      const sel = editor.getSelection();
      const model = editor.getModel();
      if (sel && model) {
        const text = model.getValueInRange(sel);
        onSelectionChange({
          text,
          range: text.trim() ? { startLine: sel.startLineNumber, endLine: sel.endLineNumber } : null
        });
        useEditorStore.getState().setSelectedCode(text);
      }
    });
    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyS, () => {
      const { activeFilePath, saveFile } = useEditorStore.getState();
      if (activeFilePath) void saveFile(activeFilePath);
    });
    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyK, onToggleInlineBar);
    // Visual Studio / VS Code Shortcuts: F12 Go to Definition, Shift+F12 Find All References, Shift+Alt+F Format
    editor.addAction({
      id: 'escode.goToDefinition',
      label: 'Go to Definition (F12)',
      keybindings: [monaco.KeyCode.F12],
      contextMenuGroupId: 'navigation',
      contextMenuOrder: 1,
      run: () => {
        void goToDefinition(editor);
      }
    });
    editor.addAction({
      id: 'escode.findAllReferences',
      label: 'Find All References (Shift+F12)',
      keybindings: [monaco.KeyMod.Shift | monaco.KeyCode.F12],
      contextMenuGroupId: 'navigation',
      contextMenuOrder: 2,
      run: () => {
        void findAllReferences(editor);
      }
    });
    editor.addCommand(monaco.KeyMod.Shift | monaco.KeyMod.Alt | monaco.KeyCode.KeyF, () => {
      void editor.getAction('editor.action.formatDocument')?.run();
    });
    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyG, () => {
      void editor.getAction('editor.action.gotoLine')?.run();
    });

    const jump = useEditorStore.getState().jumpToLine;
    const mountedPath = useEditorStore.getState().activeFilePath;
    if (jump && mountedPath && samePath(jump.path, mountedPath)) {
      editor.revealLineInCenter(jump.line);
      editor.setPosition({ lineNumber: jump.line, column: 1 });
    }
  };

  if (activeDiffView) {
    return (
      <DiffEditor
        height="100%"
        theme={monacoTheme}
        language={activeDiffView.language}
        original={activeDiffView.original}
        modified={activeDiffView.modified}
        options={{
          readOnly: true,
          renderSideBySide: sideBySideDiff,
          minimap: { enabled: true },
          fontSize: 13.5,
          fontFamily: FONT_FAMILY,
          scrollBeyondLastLine: false,
          renderIndicators: true
        }}
      />
    );
  }

  if (!activeFile) return null;

  return (
    <Editor
      height="100%"
      theme={monacoTheme}
      path={toMonacoModelPath(activeFile.relativePath)}
      language={detectLanguage(activeFile.relativePath)}
      value={activeFile.content}
      onChange={(val) => useEditorStore.getState().changeFileContent(activeFile.relativePath, val ?? '')}
      onMount={handleMount}
      options={{
        minimap: { enabled: true },
        fontSize: 13.5,
        fontFamily: FONT_FAMILY,
        automaticLayout: true,
        scrollBeyondLastLine: false,
        smoothScrolling: true,
        tabSize: 2,
        inlineSuggest: { enabled: true, showToolbar: 'onHover' }
      }}
    />
  );
};

export default MonacoViewport;
