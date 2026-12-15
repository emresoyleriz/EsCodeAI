import { describe, expect, it } from 'vitest';
import { detectLanguage, isMarkdownPath, isPlanPath, toMonacoModelPath } from './language';
import { defaultMarkdownViewMode } from './markdownView';

describe('detectLanguage for Markdown', () => {
  it('maps every Markdown extension, in any case and slash style, to the markdown language', () => {
    expect(detectLanguage('plans/plan-20261215-ab12cd34.md')).toBe('markdown');
    expect(detectLanguage('plans\\plan-20261215-ab12cd34.md')).toBe('markdown');
    expect(detectLanguage('C:\\Users\\dev\\proje\\README.MD')).toBe('markdown');
    expect(detectLanguage('docs/notes.markdown')).toBe('markdown');
    expect(detectLanguage('docs/page.mdx')).toBe('markdown');
  });

  it('reads the extension of the file name, not of a dotted folder', () => {
    expect(detectLanguage('src/app.v2/Makefile')).toBe('plaintext');
    expect(detectLanguage('.gitignore')).toBe('plaintext');
    expect(detectLanguage('notes.txt')).toBe('plaintext');
  });

  it('tells Markdown files apart', () => {
    expect(isMarkdownPath('plans/x.md')).toBe(true);
    expect(isMarkdownPath('notes.txt')).toBe(false);
  });
});

describe('isPlanPath / default Markdown view', () => {
  it('recognises plan files with either slash', () => {
    expect(isPlanPath('plans/plan-1.md')).toBe(true);
    expect(isPlanPath('plans\\plan-1.md')).toBe(true);
    expect(isPlanPath('PLANS/Plan-1.MD')).toBe(true);
    expect(isPlanPath('docs/plans.md')).toBe(false);
    expect(isPlanPath('plans/notes.txt')).toBe(false);
  });

  it('opens plans rendered and other Markdown files as source', () => {
    expect(defaultMarkdownViewMode('plans/plan-1.md')).toBe('preview');
    expect(defaultMarkdownViewMode('plans\\plan-1.md')).toBe('preview');
    expect(defaultMarkdownViewMode('api:plans/plan-1.md')).toBe('preview');
    expect(defaultMarkdownViewMode('README.md')).toBe('source');
  });
});

describe('detectLanguage & toMonacoModelPath for code files', () => {
  it('recognises TSX, JSX, TypeScript, and common code extensions', () => {
    expect(detectLanguage('src/components/Navbar.tsx')).toBe('typescript');
    expect(detectLanguage('src/components/App.jsx')).toBe('javascript');
    expect(detectLanguage('src/index.mts')).toBe('typescript');
    expect(detectLanguage('main.rs')).toBe('rust');
    expect(detectLanguage('cmd/server/main.go')).toBe('go');
    expect(detectLanguage('Dockerfile')).toBe('dockerfile');
  });

  it('normalizes relative, Windows, and multi-root paths into Monaco file:/// URIs', () => {
    expect(toMonacoModelPath('src/components/Navbar.tsx')).toBe('file:///src/components/Navbar.tsx');
    expect(toMonacoModelPath('src\\components\\Navbar.tsx')).toBe('file:///src/components/Navbar.tsx');
    expect(toMonacoModelPath('api:src/components/Navbar.tsx')).toBe('file:///api/src/components/Navbar.tsx');
  });
});
