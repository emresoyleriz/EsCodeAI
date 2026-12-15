import React, { useMemo, useState } from 'react';
import { Check, HelpCircle, Send, Sparkles } from 'lucide-react';
import type { ToolExecutionRecord } from '../../../types/api';

interface ClarificationOption {
  label: string;
  description?: string;
}

interface ClarificationQuestion {
  id: string;
  question: string;
  multiSelect?: boolean;
  options: ClarificationOption[];
}

const OTHER_KEY = '__other__';

function parseQuestions(tools: ToolExecutionRecord[]): ClarificationQuestion[] {
  const rec = [...tools].reverse().find((t) => t.toolName === 'ask_user_question' && t.success);
  if (!rec) return [];
  try {
    const parsed = JSON.parse(rec.argumentsJson || '{}') as { questions?: unknown[] };
    if (!Array.isArray(parsed.questions)) return [];
    const out: ClarificationQuestion[] = [];
    for (let i = 0; i < parsed.questions.length; i++) {
      const q = parsed.questions[i] as Record<string, unknown>;
      if (!q || typeof q.question !== 'string' || !Array.isArray(q.options)) continue;
      const opts: ClarificationOption[] = [];
      for (const raw of q.options) {
        if (typeof raw === 'string' && raw.trim()) {
          opts.push({ label: raw.trim() });
        } else if (raw && typeof raw === 'object' && typeof (raw as { label?: unknown }).label === 'string') {
          const obj = raw as { label: string; description?: unknown };
          opts.push({
            label: obj.label.trim(),
            description: typeof obj.description === 'string' ? obj.description.trim() : undefined
          });
        }
      }
      if (opts.length > 0) {
        out.push({
          id: typeof q.id === 'string' && q.id.trim() ? q.id.trim() : `q${i + 1}`,
          question: q.question.trim(),
          multiSelect: Boolean(q.multiSelect),
          options: opts
        });
      }
    }
    return out;
  } catch {
    return [];
  }
}

export function hasClarificationQuestions(tools: ToolExecutionRecord[] | undefined): boolean {
  return Boolean(tools?.some((t) => t.toolName === 'ask_user_question' && t.success));
}

interface ClarificationCardProps {
  tools: ToolExecutionRecord[];
  disabled?: boolean;
  onSubmitAnswers: (formattedAnswers: string) => void;
}

export const ClarificationCard: React.FC<ClarificationCardProps> = ({ tools, disabled, onSubmitAnswers }) => {
  const questions = useMemo(() => parseQuestions(tools), [tools]);
  const [selected, setSelected] = useState<Record<string, string[]>>({});
  const [otherText, setOtherText] = useState<Record<string, string>>({});
  const [submitted, setSubmitted] = useState(false);

  if (questions.length === 0) return null;

  const isLocked = Boolean(disabled || submitted);

  const toggleOption = (q: ClarificationQuestion, value: string) => {
    if (isLocked) return;
    setSelected((prev) => {
      const curr = prev[q.id] ?? [];
      if (q.multiSelect) {
        const next = curr.includes(value) ? curr.filter((x) => x !== value) : [...curr, value];
        return { ...prev, [q.id]: next };
      }
      return { ...prev, [q.id]: [value] };
    });
  };

  const formatAndSubmit = (overrideSelections?: Record<string, string[]>) => {
    const map = overrideSelections ?? selected;
    const lines = questions.map((q, idx) => {
      const picks = map[q.id] ?? [q.options[0].label];
      const resolved = picks
        .map((p) => (p === OTHER_KEY ? `Diğer: ${(otherText[q.id] ?? '').trim() || '(belirtilmedi)'}` : p))
        .join(', ');
      return `${idx + 1}. **${q.question}**\n   - Seçim: ${resolved}`;
    });
    setSubmitted(true);
    onSubmitAnswers(`Tercihlerim:\n${lines.join('\n')}\n\nBu kararlara göre detaylı uygulama planını oluştur.`);
  };

  const submitRecommended = () => {
    const defaults: Record<string, string[]> = {};
    for (const q of questions) {
      defaults[q.id] = [q.options[0].label];
    }
    setSelected(defaults);
    formatAndSubmit(defaults);
  };

  const hasAnySelection = questions.some((q) => (selected[q.id]?.length ?? 0) > 0);

  return (
    <div
      style={{
        border: '1px solid var(--border-subtle)',
        borderRadius: 8,
        background: 'var(--bg-elevated)',
        padding: '10px 12px',
        display: 'flex',
        flexDirection: 'column',
        gap: 12
      }}
    >
      <div style={{ display: 'flex', alignItems: 'center', gap: 6, fontWeight: 600, fontSize: 12.5, color: 'var(--text-primary)' }}>
        <HelpCircle size={14} color="var(--accent)" />
        <span>Plan Öncesi Netleştirme Soruları</span>
        {submitted && (
          <span className="chip" style={{ marginLeft: 'auto', fontSize: 10.5, color: '#4ade80' }}>
            <Check size={11} /> Yanıtlandı
          </span>
        )}
      </div>

      {questions.map((q, qIdx) => {
        const picks = selected[q.id] ?? [];
        const otherPicked = picks.includes(OTHER_KEY);
        return (
          <div key={q.id} style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
            <div style={{ fontSize: 12.5, fontWeight: 500, color: 'var(--text-primary)' }}>
              {qIdx + 1}. {q.question}
              {q.multiSelect && (
                <span style={{ fontSize: 11, color: 'var(--text-muted)', marginLeft: 6 }}>(Birden fazla seçilebilir)</span>
              )}
            </div>
            <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
              {q.options.map((opt) => {
                const checked = picks.includes(opt.label);
                return (
                  <label
                    key={opt.label}
                    style={{
                      display: 'flex',
                      alignItems: 'flex-start',
                      gap: 7,
                      padding: '5px 8px',
                      borderRadius: 6,
                      border: `1px solid ${checked ? 'var(--accent)' : 'var(--border-subtle)'}`,
                      background: checked ? 'rgba(59, 130, 246, 0.1)' : 'transparent',
                      cursor: isLocked ? 'default' : 'pointer',
                      fontSize: 12
                    }}
                  >
                    <input
                      type={q.multiSelect ? 'checkbox' : 'radio'}
                      name={`clarify-${q.id}`}
                      checked={checked}
                      disabled={isLocked}
                      onChange={() => toggleOption(q, opt.label)}
                      style={{ marginTop: 2 }}
                    />
                    <span style={{ display: 'flex', flexDirection: 'column', gap: 1 }}>
                      <span style={{ color: 'var(--text-primary)', fontWeight: checked ? 600 : 400 }}>{opt.label}</span>
                      {opt.description && (
                        <span style={{ fontSize: 11, color: 'var(--text-secondary)' }}>{opt.description}</span>
                      )}
                    </span>
                  </label>
                );
              })}

              <label
                style={{
                  display: 'flex',
                  alignItems: 'center',
                  gap: 7,
                  padding: '5px 8px',
                  borderRadius: 6,
                  border: `1px solid ${otherPicked ? 'var(--accent)' : 'var(--border-subtle)'}`,
                  background: otherPicked ? 'rgba(59, 130, 246, 0.1)' : 'transparent',
                  cursor: isLocked ? 'default' : 'pointer',
                  fontSize: 12
                }}
              >
                <input
                  type={q.multiSelect ? 'checkbox' : 'radio'}
                  name={`clarify-${q.id}`}
                  checked={otherPicked}
                  disabled={isLocked}
                  onChange={() => toggleOption(q, OTHER_KEY)}
                />
                <span style={{ color: 'var(--text-secondary)' }}>Diğer (özel açıklama gir)</span>
              </label>

              {otherPicked && (
                <input
                  type="text"
                  className="input-field"
                  style={{ fontSize: 12, padding: '5px 8px', marginTop: 2 }}
                  placeholder="Kendi tercihinizi veya açıklamanızı yazın..."
                  disabled={isLocked}
                  value={otherText[q.id] ?? ''}
                  onChange={(e) => setOtherText((prev) => ({ ...prev, [q.id]: e.target.value }))}
                />
              )}
            </div>
          </div>
        );
      })}

      {!submitted && (
        <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap', marginTop: 2 }}>
          <button
            type="button"
            className="btn btn-primary"
            style={{ fontSize: 12, padding: '5px 11px' }}
            disabled={isLocked || !hasAnySelection}
            onClick={() => formatAndSubmit()}
          >
            <Send size={12} /> Seçimleri Gönder ve Planı Oluştur
          </button>
          <button
            type="button"
            className="btn"
            style={{ fontSize: 12, padding: '5px 11px' }}
            disabled={isLocked}
            onClick={submitRecommended}
          >
            <Sparkles size={12} /> Önerilenlerle Devam Et
          </button>
        </div>
      )}
    </div>
  );
};
