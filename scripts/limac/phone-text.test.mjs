// How the phone page draws a message, without a browser: node --test scripts/limac/phone-text.test.mjs
import { readFileSync } from 'node:fs';
import test from 'node:test';
import assert from 'node:assert/strict';

globalThis.document = {
  createElement: tag => ({ tagName: tag.toUpperCase(), kids: [], dataset: {}, style: {}, append(...kids) { this.kids.push(...kids); } })
};
const source = readFileSync(new URL('../../Malx_AI/Remote/Page/text.js', import.meta.url), 'utf8');
const { draw } = await import('data:text/javascript,' + encodeURIComponent(source));
const shown = part => typeof part === 'string' ? part : part.kids.map(shown).join('');

test('a link says where it goes', () => {
  assert.equal(shown(draw('see [docs](https://example.com/a) here')), 'see docs (example.com) here');
});

test('a link without a real address is shown as it was written', () => {
  assert.equal(shown(draw('see [x](https://%) here')), 'see [x](https://%) here');
});
