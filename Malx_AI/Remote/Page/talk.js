// How this page talks to the app: AES-256-GCM with keys that only this phone and the computer have.
// The browser's own encryption is only there on https pages, so the cipher comes from @noble/ciphers.
import { gcm } from './lib/aes.js';

const utf8 = new TextEncoder();
const PAIR = utf8.encode('yardcat remote pair 1'), PAIRED = utf8.encode('yardcat remote paired 1');
const UP = utf8.encode('yardcat remote up 1'), DOWN = utf8.encode('yardcat remote down 1');
const STORE = 'yardcat-remote';

const join = (...parts) => {
  const all = new Uint8Array(parts.reduce((sum, part) => sum + part.length, 0));
  let at = 0;
  for (const part of parts) { all.set(part, at); at += part.length; }
  return all;
};
const toBytes = text => Uint8Array.from(atob(text.replace(/-/g, '+').replace(/_/g, '/')), c => c.charCodeAt(0));

function seal(key, context, value) {
  const nonce = crypto.getRandomValues(new Uint8Array(12));
  return join(nonce, gcm(key, nonce, context).encrypt(utf8.encode(JSON.stringify(value))));
}
const open = (key, context, message) =>
  JSON.parse(new TextDecoder().decode(gcm(key, message.subarray(0, 12), context).decrypt(message.subarray(12))));

/** The phone has to scan a code (again). */
export class Unpaired extends Error {}

async function post(path, body, patience) {
  const over = new AbortController(), clock = setTimeout(() => over.abort(), patience);
  try {
    const answer = await fetch(path, { method: 'POST', body, signal: over.signal, credentials: 'omit', headers: { 'Content-Type': 'application/octet-stream' } });
    return { status: answer.status, body: new Uint8Array(await answer.arrayBuffer()) };
  } finally {
    clearTimeout(clock);
  }
}

let keys = null, number = 0;

/** Picks up where this tab left off. The keys are gone when the tab is closed. */
export function resume() {
  try {
    const kept = JSON.parse(sessionStorage.getItem(STORE));
    keys = { id: toBytes(kept.id), up: toBytes(kept.up), down: toBytes(kept.down) };
    number = kept.number;
    return true;
  } catch { return false; }
}

export function forget() {
  keys = null;
  sessionStorage.removeItem(STORE);
}

/** Uses the secret of the scanned code once. */
export async function pair(code, name) {
  let secret;
  try { secret = toBytes(code); } catch { throw new Unpaired(); }
  if (secret.length !== 32) throw new Unpaired();
  const question = seal(secret, PAIR, { name });
  const answer = await post('/pair', question, 15000);
  if (answer.status === 409) throw new Error('Five phones are connected already. Remove one in the app first.');
  if (answer.status !== 200) throw new Unpaired();
  const given = open(secret, join(PAIRED, question.subarray(0, 12)), answer.body);
  sessionStorage.setItem(STORE, JSON.stringify({ ...given, number: 0 }));
  resume();
}

/** Sends one message and gives its answer. */
export async function ask(message, patience = 30000) {
  if (!keys) throw new Unpaired();
  const { id, up, down } = keys;
  const head = new Uint8Array(24);
  head.set(id);
  new DataView(head.buffer).setBigUint64(16, BigInt(++number));
  // Kept before it is sent: a number must never be used twice, even when the page is reloaded.
  sessionStorage.setItem(STORE, JSON.stringify({ ...JSON.parse(sessionStorage.getItem(STORE)), number }));
  const body = join(head, seal(up, join(UP, head), message));
  const answer = await post('/m', body, patience);
  if (answer.status === 403) { forget(); throw new Unpaired(); }
  if (answer.status !== 200) throw new Error('The app did not take that. Try again.');
  return open(down, join(DOWN, body.subarray(0, 36)), answer.body);
}
