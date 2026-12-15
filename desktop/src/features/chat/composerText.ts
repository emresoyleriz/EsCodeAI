import type { PastedImage } from './types';

export const COMPOSER_MIN_HEIGHT = 52;
export const COMPOSER_MAX_HEIGHT = 340;
export const COMPOSER_DEFAULT_HEIGHT = 64;

export function clampComposerHeight(height: number): number {
  return Math.min(COMPOSER_MAX_HEIGHT, Math.max(COMPOSER_MIN_HEIGHT, height));
}

/**
 * Text that is actually sent for a composer draft: the trimmed prompt plus a note listing attached images.
 * Returns `null` when there is nothing to send.
 */
export function buildOutgoingPrompt(prompt: string, images: PastedImage[]): string | null {
  const trimmed = prompt.trim();
  if (!trimmed && images.length === 0) return null;
  const imageNote = images.length > 0 ? `\n\n[Ekli Görsel(ler): ${images.map((img) => img.name).join(', ')}]` : '';
  return `${trimmed}${imageNote}`.trim();
}

/**
 * Merges text pushed from elsewhere in the IDE (selection, skill, @mention) into the current draft.
 * Plain words become a `/command `; code blocks, multi-line text and @mentions are inserted as they are.
 */
export function mergePromptInsert(current: string, insert: string): string {
  const isBareCommand = !insert.includes('\n') && !insert.includes(' ') && !insert.startsWith('/') && !insert.startsWith('@') && !insert.startsWith('```');
  const formatted = isBareCommand ? `/${insert} ` : insert;
  return current ? `${current}${insert.startsWith('@') ? ' ' : '\n'}${formatted}` : formatted;
}
