// node phone.mjs BROWSER FOLDER OUTDIR [OUTDIR as the app sees it]: plays the phone for the DevScript command "remote FOLDER".
// A headless browser with a new profile opens the link, sends a task, approves it, undoes it and sees the app turn off.
import { spawn } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
const [, , browser, folder, out, appOut = out + "/"] = process.argv, link = join(folder, 'link.txt'), commands = join(folder, 'cmd');
const wait = ms => new Promise(done => setTimeout(done, ms));
const read = () => existsSync(link) ? readFileSync(link, 'utf8').trim() : '';
setTimeout(() => { console.log('FAIL the phone took too long'); process.exit(1); }, 1000 * (process.env.PHONE_SECONDS ?? 90));
while (!read()) await wait(300);
const program = spawn(browser, ['--headless=new', '--remote-debugging-port=0', '--user-data-dir=' + mkdtempSync(join(tmpdir(), 'phone-')), '--no-first-run',
  '--no-default-browser-check', '--disable-sync', '--disable-background-networking', '--password-store=basic', '--use-mock-keychain', 'about:blank']);
const address = await new Promise(done => program.stderr.on('data', data => { const found = /ws:\/\/\S+/.exec(String(data)); if (found) done(found[0]); }));
const page = (await (await fetch(address.replace(/^ws/, 'http').replace(/\/devtools.*/, '/json'))).json()).find(target => target.type === 'page');
const socket = new WebSocket(page.webSocketDebuggerUrl), open = new Map();
await new Promise(done => socket.onopen = done);
socket.onmessage = event => { const message = JSON.parse(event.data); open.get(message.id)?.(message.result ?? {}); open.delete(message.id); };
let last = 0, failed = 0;
const call = (method, params = {}) => new Promise(done => { open.set(++last, done); socket.send(JSON.stringify({ id: last, method, params })); });
const js = async code => (await call('Runtime.evaluate', { expression: `(async()=>{${code}})()`, awaitPromise: true, returnByValue: true })).result?.value;
const app = async command => { writeFileSync(commands, command); while (existsSync(commands)) await wait(100); await wait(1200); };
const picture = async name => writeFileSync(join(out, name), Buffer.from((await call('Page.captureScreenshot')).data, 'base64'));
const tap = text => js(`const b=[...document.querySelectorAll('button')].filter(b=>b.offsetParent&&b.textContent.includes(${JSON.stringify(text)})).pop(); b?.click(); return !!b`);
const shows = async mood => { for (let i = 0; i < 50; i++) { if (await js('return document.getElementById("mood")?.textContent') === mood) return true; await wait(300); } return false; };
const began = Date.now(), check = (name, good) => { console.log(good ? 'PASS' : 'FAIL', 'phone:', name, Math.round((Date.now() - began) / 1000) + ' s'); if (!good) failed++; };

await call('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 2, mobile: true });
await call('Page.navigate', { url: read() });
check('pairs', await shows('Ready'));
await app(`shot ${appOut}remote-1-window.png`);
await js(`const t=document.getElementById('text'); t.value='CALL write_file {"path": "hours.html", "content": "<h2>Opening hours</h2>"}'; t.dispatchEvent(new Event('input')); document.getElementById('send').click()`);
check('is asked before a file is written', await shows('Needs you'));
await wait(1000); await picture('remote-2-phone.png'); await app(`shot ${appOut}remote-3-asks.png`);
check('approves', await tap('Approve once') && await shows('Done'));
await wait(1000); await tap('Undo these'); await wait(600);
check('undoes with a second tap', await tap('Tap again') && await shows('Undone'));
await app('off');
check('sees that it is off', await shows('Not connected'));
writeFileSync(commands, 'end');
await call('Browser.close');
process.exit(failed ? 1 : 0);
