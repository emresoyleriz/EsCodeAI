import React, { useEffect, useId, useState } from 'react';
import { Check, Code2, Copy, GitFork } from 'lucide-react';

interface MermaidBlockProps {
  code: string;
}

/**
 * Lazy-loaded Mermaid diagram renderer (used in Plan Preview and Chat for flowcharts, sequence diagrams, etc.).
 * Falls back cleanly to source code when syntax is invalid or in headless/jsdom environments.
 */
export const MermaidBlock: React.FC<MermaidBlockProps> = ({ code }) => {
  const reactId = useId().replace(/[^a-zA-Z0-9_-]/g, '');
  const [svg, setSvg] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [showSource, setShowSource] = useState(false);
  const [copied, setCopied] = useState(false);

  useEffect(() => {
    let cancelled = false;
    setError(null);

    const renderDiagram = async () => {
      try {
        const mod = await import('mermaid');
        const mermaid = mod.default;
        const isLight = document.documentElement.getAttribute('data-theme') === 'light';
        mermaid.initialize({
          startOnLoad: false,
          securityLevel: 'strict',
          theme: isLight ? 'default' : 'dark'
        });
        const { svg: rendered } = await mermaid.render(`mmd-${reactId}-${Date.now()}`, code.trim());
        if (!cancelled) setSvg(rendered);
      } catch (err) {
        if (!cancelled) {
          setSvg(null);
          setError(err instanceof Error ? err.message : 'Diyagram çizilemedi');
        }
      }
    };

    void renderDiagram();
    return () => {
      cancelled = true;
    };
  }, [code, reactId]);

  const copyCode = () => {
    void navigator.clipboard?.writeText(code);
    setCopied(true);
    setTimeout(() => setCopied(false), 1500);
  };

  return (
    <div
      className="mermaid-block"
      style={{
        border: '1px solid var(--border-subtle)',
        borderRadius: 8,
        background: 'var(--bg-elevated)',
        margin: '10px 0',
        overflow: 'hidden'
      }}
    >
      <div
        style={{
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'space-between',
          padding: '5px 10px',
          borderBottom: '1px solid var(--border-subtle)',
          fontSize: 11.5,
          color: 'var(--text-secondary)'
        }}
      >
        <span style={{ display: 'inline-flex', alignItems: 'center', gap: 5, fontWeight: 600 }}>
          <GitFork size={12} /> Akış / Mimari Diyagramı (Mermaid)
        </span>
        <div style={{ display: 'inline-flex', alignItems: 'center', gap: 4 }}>
          <button
            type="button"
            className="btn"
            style={{ fontSize: 11, padding: '2px 7px' }}
            onClick={() => setShowSource((v) => !v)}
          >
            <Code2 size={11} /> {showSource ? 'Diyagram' : 'Kaynak'}
          </button>
          <button type="button" className="btn" style={{ fontSize: 11, padding: '2px 7px' }} onClick={copyCode}>
            {copied ? <Check size={11} /> : <Copy size={11} />} {copied ? 'Kopyalandı' : 'Kopyala'}
          </button>
        </div>
      </div>

      {showSource || error || !svg ? (
        <div style={{ padding: 10 }}>
          {error && !showSource && (
            <div style={{ fontSize: 11, color: 'var(--text-muted)', marginBottom: 6 }}>
              Diyagram önizlenemedi — kaynak kod gösteriliyor.
            </div>
          )}
          <pre
            style={{
              margin: 0,
              fontSize: 12,
              fontFamily: 'var(--font-mono)',
              overflowX: 'auto',
              color: 'var(--text-primary)'
            }}
          >
            {code}
          </pre>
        </div>
      ) : (
        <div
          style={{ padding: 12, overflowX: 'auto', display: 'flex', justifyContent: 'center' }}
          // Mermaid renders with securityLevel: 'strict' (sanitized SVG output).
          dangerouslySetInnerHTML={{ __html: svg }}
        />
      )}
    </div>
  );
};
