/** Provider API kinds (backend LlmProviderKind): 0 OpenAI-compatible, 1 Anthropic, 2 LCW GPT. */
export const PROVIDER_KIND_OPENAI = 0;
export const PROVIDER_KIND_ANTHROPIC = 1;
export const PROVIDER_KIND_LCW_GPT = 2;

export interface ProviderKindOption {
  value: number;
  /** Text in the add-provider form and the "API Türü" selector. */
  label: string;
  /** Short text of the chip on a provider card. */
  chip: string;
  /** Prefilled base URL when this kind is picked in the add-provider form ('' shows the placeholder). */
  defaultUrl: string;
  urlPlaceholder: string;
  modelPlaceholder: string;
  keyPlaceholder: string;
}

export const PROVIDER_KINDS: readonly ProviderKindOption[] = [
  {
    value: PROVIDER_KIND_OPENAI,
    label: 'OpenAI-Compatible (/v1/chat/completions)',
    chip: 'OpenAI-Compatible',
    defaultUrl: 'http://127.0.0.1:1234/v1',
    urlPlaceholder: 'Base URL (e.g. http://127.0.0.1:1234/v1)',
    modelPlaceholder: 'Default Model ID (e.g. google/gemma-4-12b-qat)',
    keyPlaceholder: 'API Key (leave blank for local LM Studio / Ollama)'
  },
  {
    value: PROVIDER_KIND_ANTHROPIC,
    label: 'Anthropic Claude (/v1/messages)',
    chip: 'Anthropic API',
    defaultUrl: 'https://api.anthropic.com',
    urlPlaceholder: 'Base URL (e.g. https://api.anthropic.com)',
    modelPlaceholder: 'Default Model ID (e.g. claude-sonnet-4-5)',
    keyPlaceholder: 'API Key'
  },
  {
    value: PROVIDER_KIND_LCW_GPT,
    label: 'LCW GPT (şirket)',
    chip: 'LCW GPT',
    defaultUrl: '',
    urlPlaceholder: 'Sunucu adresi (ör. https://lcwgpt-test.lcwaikiki.com)',
    modelPlaceholder: 'Model anahtarı (ör. gemini-2.5-pro)',
    keyPlaceholder: 'API anahtarı (sk_...)'
  }
];

export function providerKindOption(kind: number): ProviderKindOption {
  return PROVIDER_KINDS.find((k) => k.value === kind) ?? PROVIDER_KINDS[0];
}

/** Chip text of a provider card. */
export function providerKindLabel(kind: number): string {
  return PROVIDER_KINDS.find((k) => k.value === kind)?.chip ?? `Bilinmeyen tür (${kind})`;
}

export const OPENAI_HTML_HINT = "Bu adres OpenAI uyumlu değil gibi görünüyor; LCW GPT ise API Türü'nü 'LCW GPT' seçin.";

/** An HTML page parsed as JSON: "'<' is not valid JSON", "'<' is an invalid start of a value", raw markup. */
function looksLikeHtmlAnswer(message: string): boolean {
  const text = message.toLowerCase();
  return (
    text.includes("'<'") ||
    text.includes('"<"') ||
    text.includes('<!doctype') ||
    text.includes('<html') ||
    text.includes('is not valid json') ||
    text.includes('invalid start of a value')
  );
}

/** Adds the "pick LCW GPT" hint when an OpenAI-compatible provider got an HTML page back. */
export function withProviderKindHint(kind: number, message: string): string {
  if (kind !== PROVIDER_KIND_OPENAI || !looksLikeHtmlAnswer(message) || message.includes(OPENAI_HTML_HINT)) {
    return message;
  }
  return `${message}\n${OPENAI_HTML_HINT}`;
}
