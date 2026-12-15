import { File, FileCode, FileJson, FileText } from 'lucide-react';

export function renderExplorerFileIcon(name: string) {
  const lower = name.toLowerCase();
  const ext = lower.includes('.') ? (lower.split('.').pop() ?? '') : '';
  switch (ext) {
    case 'tsx':
    case 'jsx':
      return <FileCode size={13.5} color="#38bdf8" style={{ flexShrink: 0 }} />;
    case 'ts':
    case 'mts':
    case 'cts':
      return <FileCode size={13.5} color="#3b82f6" style={{ flexShrink: 0 }} />;
    case 'js':
    case 'mjs':
    case 'cjs':
      return <FileCode size={13.5} color="#facc15" style={{ flexShrink: 0 }} />;
    case 'cs':
    case 'csproj':
    case 'sln':
      return <FileCode size={13.5} color="#c084fc" style={{ flexShrink: 0 }} />;
    case 'json':
    case 'jsonc':
    case 'json5':
      return <FileJson size={13.5} color="#f59e0b" style={{ flexShrink: 0 }} />;
    case 'css':
    case 'scss':
    case 'less':
      return <FileCode size={13.5} color="#f472b6" style={{ flexShrink: 0 }} />;
    case 'html':
    case 'htm':
    case 'vue':
    case 'svelte':
      return <FileCode size={13.5} color="#fb923c" style={{ flexShrink: 0 }} />;
    case 'md':
    case 'markdown':
    case 'mdx':
      return <FileText size={13.5} color="#60a5fa" style={{ flexShrink: 0 }} />;
    case 'txt':
      return <FileText size={13.5} color="#9ca3af" style={{ flexShrink: 0 }} />;
    case 'py':
      return <FileCode size={13.5} color="#34d399" style={{ flexShrink: 0 }} />;
    case 'yml':
    case 'yaml':
    case 'toml':
    case 'ini':
    case 'xml':
    case 'svg':
      return <FileCode size={13.5} color="#a78bfa" style={{ flexShrink: 0 }} />;
    case 'rs':
    case 'go':
    case 'java':
    case 'kt':
    case 'cpp':
    case 'c':
    case 'h':
    case 'hpp':
    case 'php':
    case 'rb':
    case 'swift':
    case 'dart':
    case 'sql':
    case 'sh':
    case 'ps1':
    case 'bat':
    case 'graphql':
      return <FileCode size={13.5} color="#2dd4bf" style={{ flexShrink: 0 }} />;
    default:
      return <File size={13.5} color="#9ca3af" style={{ flexShrink: 0 }} />;
  }
}
