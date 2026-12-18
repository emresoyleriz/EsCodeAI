import React from 'react';
import { Clock, X } from 'lucide-react';
import { useChatStore } from '../store';

/** Messages that wait for the running turn to end: each can be dropped before it is sent. */
export const QueuedPromptsList: React.FC = () => {
  const queued = useChatStore((s) => s.queuedPrompts);
  if (queued.length === 0) return null;
  const chat = useChatStore.getState();

  return (
    <div
      className="work-trace-drawer"
      style={{ borderColor: 'rgba(234, 179, 8, 0.35)' }}
      role="region"
      aria-label="Sırada bekleyen mesajlar"
    >
      <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 8 }}>
        <span style={{ display: 'inline-flex', alignItems: 'center', gap: 5, fontWeight: 600 }}>
          <Clock size={12} /> Sırada bekleyen ({queued.length})
        </span>
        {queued.length > 1 && (
          <button type="button" className="reject-all-link" onClick={() => chat.clearQueuedPrompts()}>
            Tümünü kaldır
          </button>
        )}
      </div>
      <ol style={{ listStyle: 'none', margin: 0, padding: 0, display: 'flex', flexDirection: 'column', gap: 4 }}>
        {queued.map((q) => (
          <li key={q.id} style={{ display: 'flex', alignItems: 'flex-start', gap: 6 }}>
            <div style={{ flex: 1, minWidth: 0 }}>
              <div
                style={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}
                title={q.prompt}
                data-testid="queued-prompt"
              >
                {q.prompt}
              </div>
              {q.attachedFiles.length > 0 && (
                <div style={{ display: 'flex', gap: 4, flexWrap: 'wrap', marginTop: 2 }}>
                  {q.attachedFiles.map((f) => (
                    <span key={f} className="chip" style={{ fontSize: 10 }}>
                      @{f}
                    </span>
                  ))}
                </div>
              )}
            </div>
            <button
              type="button"
              className="icon-btn"
              title="Sıradan kaldır"
              aria-label={`Sıradan kaldır: ${q.prompt.slice(0, 40)}`}
              onClick={() => chat.removeQueuedPrompt(q.id)}
            >
              <X size={12} />
            </button>
          </li>
        ))}
      </ol>
    </div>
  );
};
