import React from 'react';
import { ChevronDown, ChevronRight, Wrench } from 'lucide-react';
import { pressable } from '../../../shared/helpers/a11y';
import type { ToolExecutionRecord } from '../../../types/api';
import { describeToolLive, toolStatus } from '../toolDescriptions';
import { ToolDiagnosticsNote } from './ToolDiagnosticsNote';

interface ToolCallCardProps {
  tool: ToolExecutionRecord;
  expanded: boolean;
  onToggle: () => void;
}

/** One tool call in the work trace: verb, target, duration / blocked state and expandable arguments + result. */
export const ToolCallCard: React.FC<ToolCallCardProps> = ({ tool: t, expanded: isToolExpanded, onToggle }) => {
  const desc = describeToolLive(t);
  return (
    <div data-status={toolStatus(t)} style={{ borderTop: '1px solid rgba(255,255,255,0.05)', paddingTop: 5 }}>
      <div
        style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', cursor: 'pointer' }}
        {...pressable(() => onToggle())}
      >
        <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
          {isToolExpanded ? <ChevronDown size={11} /> : <ChevronRight size={11} />}
          <Wrench size={11} color={t.allowed && t.success ? '#60a5fa' : '#f87171'} />
          <span style={{ color: 'var(--text-primary)', fontWeight: 500 }}>{desc.verb}</span>
          <span style={{ fontFamily: 'var(--font-mono)', fontSize: 11 }}>{desc.target}</span>
        </div>
        <span style={{ fontSize: 10.5, color: t.allowed && (t.success || !t.durationMs) ? '#4ade80' : '#f87171' }}>
          {!t.allowed ? 'Blocked' : !t.durationMs ? '...' : !t.success ? 'Failed' : `${t.durationMs}ms`}
        </span>
      </div>
      <ToolDiagnosticsNote tool={t} />
      {isToolExpanded && (
        <pre
          style={{
            marginTop: 4,
            padding: 6,
            background: '#111215',
            borderRadius: 6,
            fontSize: 11,
            maxHeight: 140,
            overflow: 'auto',
            whiteSpace: 'pre-wrap'
          }}
        >
          {`Args: ${t.argumentsJson}\n\n${t.resultContent || ''}`}
        </pre>
      )}
    </div>
  );
};
