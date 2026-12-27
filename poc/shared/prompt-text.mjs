// Prompt text stays in the collector. Resolve long messages only for a detail
// request, never while computing or serializing the activity index.
import { deflateRawSync, inflateRawSync } from 'node:zlib';

export const MAX_PROMPT_CHARS = 256 * 1024;
const packedText = Symbol('packedPrompt');

export function promptMessage(time, preview, text) {
  const message = { time, preview };
  if (!text) return message;
  if (text.length <= 8000) {
    message.fullText = text;
    return message;
  }

  // Bound memory even if a transcript contains a pasted file or an inline image.
  if (text.length > MAX_PROMPT_CHARS) {
    message.truncated = true;
    text = text.slice(0, MAX_PROMPT_CHARS).replace(/[\uD800-\uDBFF]$/, '').trimEnd() + '…';
  }
  message[packedText] = deflateRawSync(text, { level: 1 });
  return message;
}

export function messageFullText(message) {
  const packed = message?.[packedText];
  return packed ? inflateRawSync(packed, { maxOutputLength: (MAX_PROMPT_CHARS + 1) * 3 }).toString('utf8')
    : message?.fullText;
}
