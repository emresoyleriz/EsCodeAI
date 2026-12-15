import React, { useState } from 'react';
import { Plus } from 'lucide-react';
import { useSettingsStore } from '../store';
import { NewProviderForm } from './NewProviderForm';
import { ProviderCard } from './ProviderCard';
import { WebSearchSettings } from './WebSearchSettings';

export const ModelStudioSection: React.FC = () => {
  const providers = useSettingsStore((s) => s.providers);
  const [showNewProvider, setShowNewProvider] = useState(false);

  return (
    <>
      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
        <span style={{ color: 'var(--text-secondary)', fontSize: 12.5 }}>
          Connect Local servers (LM Studio <code>http://127.0.0.1:1234/v1</code>, Ollama, vLLM) or Paid APIs (OpenAI,
          Anthropic Claude, OpenRouter). API keys are encrypted at rest via Windows DPAPI. Özel ağ geçitleri için API
          Türü olarak &quot;Diğer&quot; seçin.
        </span>
        <button className="btn btn-primary" onClick={() => setShowNewProvider((v) => !v)}>
          <Plus size={13} /> Add Provider
        </button>
      </div>

      {showNewProvider && <NewProviderForm onDone={() => setShowNewProvider(false)} />}

      {providers.map((p) => (
        <ProviderCard key={p.id} provider={p} />
      ))}

      <WebSearchSettings />
    </>
  );
};
