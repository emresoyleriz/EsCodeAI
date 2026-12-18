import React, { useState } from 'react';
import { Brain, ChevronDown, ChevronRight } from 'lucide-react';
import type { ToolExecutionRecord } from '../../../types/api';
import { describeToolLive, toolStatus } from '../toolDescriptions';
import { ToolCallCard } from './ToolCallCard';
import { pressable } from '../../../shared/helpers/a11y';

/** Closed-by-default "Worked for 15s >" / "Thinking for 2s" / "Editing tetris.html 22s >" trace */
export const WorkTraceCollapsible: React.FC<{
  isLive?: boolean;
  elapsedSec: number;
  reasoning?: string | null;
  tools: ToolExecutionRecord[];
}> = ({ isLive, elapsedSec, reasoning, tools }) => {
  const [open, setOpen] = useState(false);
  const [openToolId, setOpenToolId] = useState<string | null>(null);

  const hasDetails = Boolean(reasoning || tools.length > 0);
  if (!isLive && !hasDetails && elapsedSec <= 0) return null;

  let headerNode: React.ReactNode;
  if (isLive) {
    const runningTool = [...tools].reverse().find((t) => toolStatus(t) === 'running') ?? null;
    if (runningTool) {
      const desc = describeToolLive(runningTool);
      headerNode = (
        <>
          <span className="status-verb">
            {desc.verb} {desc.target}
          </span>
          <span>{elapsedSec}s</span>
          {open ? <ChevronDown size={13} /> : <ChevronRight size={13} />}
        </>
      );
    } else {
      headerNode = (
        <>
          <span className="status-verb">{tools.length > 0 ? `Çalışıyor (${tools.length} adım)` : 'Düşünüyor'}</span>
          <span>{elapsedSec}s</span>
          {hasDetails && (open ? <ChevronDown size={13} /> : <ChevronRight size={13} />)}
        </>
      );
    }
  } else {
    headerNode = (
      <>
        {/* The duration is shown only when it was measured; older messages have none. */}
        <span>
          {elapsedSec > 0 ? `Worked for ${elapsedSec}s` : tools.length > 0 ? `${tools.length} adım` : 'Düşünce süreci'}
        </span>
        {hasDetails && (open ? <ChevronDown size={13} /> : <ChevronRight size={13} />)}
      </>
    );
  }

  return (
    <div>
      <div
        className="work-status-trigger"
        {...pressable(() => hasDetails && setOpen((v) => !v))}
        title={hasDetails ? 'LLM düşünce sürecini ve yaptığı işlemleri görmek için tıkla' : undefined}
      >
        {headerNode}
      </div>

      {open && hasDetails && (
        <div className="work-trace-drawer">
          {reasoning && (
            <div>
              <div
                style={{
                  display: 'flex',
                  alignItems: 'center',
                  gap: 5,
                  fontWeight: 600,
                  color: '#a78bfa',
                  marginBottom: 4
                }}
              >
                <Brain size={12} /> Düşünce Süreci (Thinking)
              </div>
              <div
                style={{
                  whiteSpace: 'pre-wrap',
                  maxHeight: 180,
                  overflowY: 'auto',
                  fontSize: 11.5,
                  paddingLeft: 4,
                  borderLeft: '2px solid rgba(167, 139, 250, 0.3)'
                }}
              >
                {reasoning}
              </div>
            </div>
          )}

          {tools.map((t) => (
            <ToolCallCard
              key={t.callId}
              tool={t}
              expanded={openToolId === t.callId}
              onToggle={() => setOpenToolId(openToolId === t.callId ? null : t.callId)}
            />
          ))}
        </div>
      )}
    </div>
  );
};
