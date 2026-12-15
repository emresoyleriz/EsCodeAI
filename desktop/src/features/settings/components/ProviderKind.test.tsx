import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { apiClient } from '../../../services/apiClient';
import { makeProvider } from '../../../test/factories';
import { resetStores } from '../../../test/resetStores';
import type { ProviderViewDto } from '../../../types/api';
import { OPENAI_HTML_HINT, providerKindLabel, withProviderKindHint } from '../providerKindLabel';
import { NewProviderForm } from './NewProviderForm';
import { ProviderCard } from './ProviderCard';

beforeEach(() => {
  vi.restoreAllMocks();
  resetStores();
});

describe('NewProviderForm', () => {
  it('offers LCW GPT with its placeholders and saves kind 2 as a remote provider', async () => {
    const saveProvider = vi.spyOn(apiClient, 'saveProvider').mockResolvedValue(makeProvider());
    vi.spyOn(apiClient, 'getProviders').mockResolvedValue([]);
    const onDone = vi.fn();
    render(<NewProviderForm onDone={onDone} />);

    const kind = screen.getByLabelText('API Türü');
    expect(within(kind).getByRole('option', { name: 'LCW GPT (şirket)' })).toBeInTheDocument();
    await userEvent.selectOptions(kind, 'LCW GPT (şirket)');

    const url = screen.getByLabelText('Base URL');
    expect(url).toHaveValue('');
    expect(url).toHaveAttribute('placeholder', expect.stringContaining('https://lcwgpt-test.lcwaikiki.com'));
    expect(screen.getByLabelText('API Key')).toHaveAttribute('placeholder', expect.stringContaining('sk_'));
    expect(screen.getByLabelText('Default Model ID')).toHaveAttribute(
      'placeholder',
      expect.stringContaining('gemini-2.5-pro')
    );

    await userEvent.type(screen.getByPlaceholderText(/Provider Name/), 'LCW GPT');
    await userEvent.type(url, 'https://lcwgpt-test.lcwaikiki.com');
    await userEvent.type(screen.getByLabelText('Default Model ID'), 'gemini-2.5-pro');
    await userEvent.type(screen.getByLabelText('API Key'), 'sk_test_value');
    await userEvent.click(screen.getByRole('button', { name: 'Save Provider' }));

    const [saved, key] = saveProvider.mock.calls[0];
    expect(saved).toMatchObject({
      name: 'LCW GPT',
      kind: 2,
      baseUrl: 'https://lcwgpt-test.lcwaikiki.com',
      isLocal: false,
      defaultModel: 'gemini-2.5-pro'
    });
    expect(key).toBe('sk_test_value');
    expect(onDone).toHaveBeenCalled();
  });

  it('keeps a URL the user typed when the kind changes', async () => {
    render(<NewProviderForm onDone={() => undefined} />);
    const url = screen.getByLabelText('Base URL');
    await userEvent.clear(url);
    await userEvent.type(url, 'https://my.gateway');

    await userEvent.selectOptions(screen.getByLabelText('API Türü'), 'LCW GPT (şirket)');

    expect(url).toHaveValue('https://my.gateway');
  });
});

describe('ProviderCard', () => {
  it('shows the kind chip and saves a new API type', async () => {
    const provider = makeProvider({ id: 'lcw', name: 'Gateway', kind: 0, isLocal: false });
    const saveProvider = vi.spyOn(apiClient, 'saveProvider').mockResolvedValue(provider);
    vi.spyOn(apiClient, 'getProviders').mockResolvedValue([provider]);
    render(<ProviderCard provider={provider} />);

    expect(screen.getByTestId('provider-kind-chip')).toHaveTextContent('OpenAI-Compatible');
    await userEvent.selectOptions(screen.getByLabelText('API Türü'), 'LCW GPT (şirket)');

    expect((saveProvider.mock.calls[0][0] as unknown as ProviderViewDto).kind).toBe(2);
    expect(saveProvider.mock.calls[0][1]).toBeNull();
  });

  it('labels an LCW GPT provider', () => {
    render(<ProviderCard provider={makeProvider({ kind: 2, isLocal: false })} />);

    expect(screen.getByTestId('provider-kind-chip')).toHaveTextContent('LCW GPT');
    expect(screen.getByLabelText('API Türü')).toHaveValue('2');
  });

  it('suggests LCW GPT when an OpenAI-compatible endpoint answers with HTML', async () => {
    vi.spyOn(apiClient, 'testProvider').mockResolvedValue({
      success: false,
      message: "Connection failed: '<' is an invalid start of a value. LineNumber: 0",
      latencyMs: 12
    });
    render(<ProviderCard provider={makeProvider({ kind: 0 })} />);

    await userEvent.click(screen.getByRole('button', { name: /Test Connection/ }));

    expect(await screen.findByText(/OpenAI uyumlu değil gibi görünüyor/)).toBeInTheDocument();
  });
});

describe('providerKindLabel', () => {
  it('names every kind', () => {
    expect(providerKindLabel(0)).toBe('OpenAI-Compatible');
    expect(providerKindLabel(1)).toBe('Anthropic API');
    expect(providerKindLabel(2)).toBe('LCW GPT');
    expect(providerKindLabel(9)).toContain('9');
  });

  it('adds the HTML hint only for OpenAI-compatible providers', () => {
    const html = 'Unexpected token \'<\', "<!DOCTYPE "... is not valid JSON';
    expect(withProviderKindHint(0, html)).toContain(OPENAI_HTML_HINT);
    expect(withProviderKindHint(2, html)).toBe(html);
    expect(withProviderKindHint(0, 'LLM API Error (401): bad key')).toBe('LLM API Error (401): bad key');
  });
});
