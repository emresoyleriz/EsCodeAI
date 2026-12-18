import * as monaco from 'monaco-editor';
import { loader } from '@monaco-editor/react';
import { registerCodeColorizer } from '../chat/codeHighlight';
import editorWorker from 'monaco-editor/esm/vs/editor/editor.worker?worker';
import jsonWorker from 'monaco-editor/esm/vs/language/json/json.worker?worker';
import cssWorker from 'monaco-editor/esm/vs/language/css/css.worker?worker';
import htmlWorker from 'monaco-editor/esm/vs/language/html/html.worker?worker';
import tsWorker from 'monaco-editor/esm/vs/language/typescript/ts.worker?worker';

// Bundled (offline) Monaco: language workers are served by Vite instead of the default CDN loader.
self.MonacoEnvironment = {
  getWorker(_, label) {
    if (label === 'json') return new jsonWorker();
    if (label === 'css' || label === 'scss' || label === 'less') return new cssWorker();
    if (label === 'html' || label === 'handlebars' || label === 'razor') return new htmlWorker();
    if (label === 'typescript' || label === 'javascript') return new tsWorker();
    return new editorWorker();
  }
};

// Configure TypeScript & JavaScript defaults so .tsx / .jsx / modern ES modules parse cleanly
// without false "Cannot find module" squiggles (real project diagnostics come from useDiagnosticMarkers).
const sharedCompilerOptions: monaco.languages.typescript.CompilerOptions = {
  target: monaco.languages.typescript.ScriptTarget.ESNext,
  module: monaco.languages.typescript.ModuleKind.ESNext,
  moduleResolution: monaco.languages.typescript.ModuleResolutionKind.NodeJs,
  jsx: monaco.languages.typescript.JsxEmit.ReactJSX,
  allowJs: true,
  allowNonTsExtensions: true,
  esModuleInterop: true,
  allowSyntheticDefaultImports: true,
  isolatedModules: true,
  skipLibCheck: true,
  noEmit: true
};

monaco.languages.typescript.typescriptDefaults.setCompilerOptions(sharedCompilerOptions);
monaco.languages.typescript.javascriptDefaults.setCompilerOptions(sharedCompilerOptions);
monaco.languages.typescript.typescriptDefaults.setDiagnosticsOptions({
  noSemanticValidation: true,
  noSyntaxValidation: false
});
monaco.languages.typescript.javascriptDefaults.setDiagnosticsOptions({
  noSemanticValidation: true,
  noSyntaxValidation: false
});
monaco.languages.json.jsonDefaults.setDiagnosticsOptions({
  validate: true,
  allowComments: true,
  trailingCommas: 'ignore'
});

loader.config({ monaco });

// Chat code blocks use the same tokenizers and theme colours as the editor.
registerCodeColorizer((code, languageId) => monaco.editor.colorize(code, languageId, { tabSize: 2 }));
