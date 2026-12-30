import { ask, forget, pair, resume, Unpaired } from './talk.js';
import { draw, make } from './text.js';

const $ = id => document.getElementById(id);
const cards = new Map(), shown = new Map();
let revision = 0, head = null, asked = 0, busy = false, connected = false, askReady = 0;

const TITLES = { Ready: 'Ready', Working: 'Working', NeedsYou: 'Needs you', Done: 'Done', Undo: 'Undone', Asleep: 'Asleep' };
const SLEEPING = 'M9 9.5C9 6.9 12 5.5 14 7.2L24.5 16C29.4 14.58 34.6 14.58 39.5 16L50 7.2C52 5.5 55 6.9 55 9.5V36C55 48.7 44.7 57 32 57C19.3 57 9 48.7 9 36ZM28.2 38.16Q26.87 36.96 25.66 38.3Q24.46 39.63 25.8 40.84L30.2 44.8V50Q30.2 51.8 32 51.8Q33.8 51.8 33.8 50V44.8L38.2 40.84Q39.54 39.63 38.34 38.3Q37.13 36.96 35.8 38.16L32 41.58ZM19.22 31.07Q18.29 29.65 16.87 30.58Q15.45 31.51 16.38 32.93Q18.86 36.7 21.75 36.7Q24.64 36.7 27.12 32.93Q28.05 31.51 26.63 30.58Q25.21 29.65 24.28 31.07Q22.81 33.3 21.75 33.3Q20.69 33.3 19.22 31.07ZM39.72 31.07Q38.79 29.65 37.37 30.58Q35.95 31.51 36.88 32.93Q39.36 36.7 42.25 36.7Q45.14 36.7 47.62 32.93Q48.55 31.51 47.13 30.58Q45.71 29.65 44.78 31.07Q43.31 33.3 42.25 33.3Q41.19 33.3 39.72 31.07Z';

function say(title, words, off) {
  $('mood').textContent = title;
  $('words').textContent = words;
  document.documentElement.classList.toggle('off', off);
  $('shape').setAttribute('d', off ? SLEEPING : head.shape);
  $('eyes').setAttribute('d', off ? 'M15 20h34v26H40v9H24v-9H15z' : head.eyes);
  $('cat').classList.toggle('working', !off && head.mood === 'Working');
  connected = !off;
  buttons();
}

function buttons() {
  const running = !!head?.running;
  $('stop').hidden = !running;
  $('stop').disabled = $('goalbutton').disabled = !connected || busy;
  $('send').disabled = !connected || busy || !$('text').value.trim();
  $('text').placeholder = running ? 'Add to the task' : 'Message Yardcat';
  for (const button of document.querySelectorAll('.undo, .files button')) button.disabled = !connected || busy;
  // A card that comes up under a finger must not be answered by it.
  for (const button of document.querySelectorAll('#ask button')) button.disabled = !connected || busy || Date.now() < askReady;
}

let problemClock;
function problem(text) {
  $('problem').textContent = text ?? '';
  $('problem').hidden = !text;
  clearTimeout(problemClock);
  if (text) problemClock = setTimeout(() => problem(), 8000);
}

/** Does one thing in the app. True when it was done. */
async function act(message) {
  if (busy) return false;
  busy = true; buttons(); problem();
  try {
    const answer = await ask(message);
    if (answer.problem) problem(answer.problem);
    return !answer.problem;
  } catch (error) {
    if (error instanceof Unpaired) out(); else problem('Your computer did not answer. Check the chat before you try again: it may have arrived.');
    return false;
  } finally { busy = false; buttons(); }
}

function drawCard(card) {
  const before = shown.get(card.id), open = new Set([...before?.querySelectorAll('details[open]') ?? []].map(details => details.dataset.key));
  const user = /^(user|you)$/i.test(card.role);
  const element = make('article', 'card' + (user ? ' user' : ''), draw(card.text));
  element.setAttribute('aria-label', user ? 'You' : card.label || 'Yardcat');
  for (const details of element.querySelectorAll('details')) details.open = open.has(details.dataset.key);
  if (card.files.length) {
    const files = make('div', 'files');
    for (const file of card.files) {
      const button = make('button', '', make('span', 'name', file.name));
      button.type = 'button';
      if (file.plus != null) button.append(make('span', 'plus', '+' + file.plus), make('span', 'minus', '−' + (file.minus ?? 0)));
      button.addEventListener('click', () => showFile(card.id, file));
      files.append(button);
    }
    element.append(files);
  }
  if (card.undo) {
    const undo = make('button', 'undo', 'Undo these changes');
    undo.type = 'button';
    // A second tap instead of the browser's own question: the browsers inside camera apps often don't show that one.
    let sure = 0;
    const calm = () => { sure = 0; undo.textContent = 'Undo these changes'; };
    undo.addEventListener('click', async () => {
      if (!sure) {
        sure = Date.now();
        undo.textContent = 'Tap again to put the files back';
        setTimeout(calm, 5000);
      } else if (Date.now() - sure > 400) {
        calm();
        await act({ t: 'undo', card: card.id });
      }
    });
    element.append(undo);
  }
  if (before) before.replaceWith(element);
  shown.set(card.id, element);
  return element;
}

function drawAll(news) {
  const atEnd = innerHeight + scrollY > document.documentElement.scrollHeight - 80 || !revision;
  head = news.head;
  for (const card of news.cards) { cards.set(card.id, card); drawCard(card); }
  for (const id of [...shown.keys()]) if (!news.order.includes(id)) { shown.get(id).remove(); shown.delete(id); cards.delete(id); }
  $('cards').querySelector('.empty')?.remove();
  news.order.forEach((id, i) => { if ($('cards').children[i] !== shown.get(id)) $('cards').insertBefore(shown.get(id), $('cards').children[i] ?? null); });
  if (!news.order.length) $('cards').append(make('p', 'empty', 'Nothing in this chat yet. Write what you want done.'));

  $('title').textContent = head.title || 'New chat';
  document.title = (head.mood === 'NeedsYou' ? 'Needs you: ' : '') + (head.title || 'Yardcat');
  $('goal').hidden = !head.goal || head.goal.done;
  if (head.goal) {
    $('goaltext').textContent = 'Goal: ' + head.goal.text;
    $('goalbutton').textContent = head.goal.active ? 'Pause' : 'Resume';
    $('goalbutton').hidden = !head.goal.active && head.running;
  }
  drawAsk();
  say(TITLES[head.mood], head.words, false);
  revision = news.rev; // Last: what could not be drawn is asked for again.
  if (atEnd) scrollTo(0, document.documentElement.scrollHeight);
}

function drawAsk() {
  const now = head.approval?.id ?? head.question?.id ?? 0;
  if (now === asked) return;
  asked = now;
  const box = $('ask');
  box.replaceChildren();
  box.hidden = !now;
  if (!now) return;
  navigator.vibrate?.(80);
  askReady = Date.now() + 800;
  setTimeout(buttons, 850);
  const button = (text, className, does) => { const b = make('button', className, text); b.type = 'button'; b.addEventListener('click', does); return b; };
  if (head.approval) {
    const { id, title, detail, reason } = head.approval;
    box.append(make('h2', '', title));
    if (reason) box.append(make('p', '', reason));
    if (detail) {
      const command = make('pre', '', detail);
      command.tabIndex = 0;
      box.append(command);
      if (command.scrollHeight > command.clientHeight + 4) command.after(make('p', '', 'This is longer than the box. Scroll in it to read all of it.'));
    }
    box.append(make('div', 'row', button('Deny', 'no', () => act({ t: 'approve', id, yes: false })), button('Approve once', 'yes', () => act({ t: 'approve', id, yes: true }))));
  } else {
    const { id, pages } = head.question;
    pages.forEach((page, n) => {
      const set = make('fieldset', '', make('legend', '', page.text));
      page.options.forEach((option, i) => {
        const input = make('input'); input.type = page.many ? 'checkbox' : 'radio'; input.name = 'q' + n; input.value = i;
        set.append(make('label', 'option', input, make('span', '', option.label, ...(option.about ? [make('small', '', option.about)] : []))));
      });
      const own = make('textarea'); own.rows = 1; own.placeholder = page.options.length ? 'Or write your own answer' : 'Your answer'; own.setAttribute('aria-label', own.placeholder);
      set.append(own); box.append(set);
    });
    const answer = skip => act({ t: 'answer', id, answers: skip ? [] : [...box.querySelectorAll('fieldset')].map(set => ({
      picked: [...set.querySelectorAll('input:checked')].map(input => +input.value), text: set.querySelector('textarea').value })) });
    box.append(make('div', 'row', button('Skip', 'no', () => answer(true)), button('Answer', 'yes', () => answer(false))));
  }
}

function sheet(title, ...inside) {
  $('sheettitle').textContent = title;
  $('sheetbody').replaceChildren(...inside);
  if (!$('sheet').open) $('sheet').showModal();
  $('sheet').scrollTop = 0;
}

async function showFile(card, file) {
  sheet(file.name, make('p', 'note', 'Loading the changes.'));
  try {
    const diff = await ask({ t: 'diff', card, file: file.n });
    if (diff.problem) return sheet(file.name, make('p', 'note', diff.problem));
    const signs = { Added: '+ ', Removed: '− ', Context: '  ', Gap: '' };
    sheet(file.name, make('div', 'diff', ...diff.rows.map(row => make('div', row.k, signs[row.k] + row.t))), ...(diff.cut ? [make('p', 'note', 'This file has more changes. See them in the app.')] : []));
  } catch (error) {
    if (error instanceof Unpaired) { $('sheet').close(); out(); } else sheet(file.name, make('p', 'note', 'Your computer did not answer. Close this and try again.'));
  }
}

$('chat').addEventListener('click', () => {
  if (!head) return;
  sheet('Chats', ...head.chats.map(chat => {
    const button = make('button', 'chat', chat.name || 'New chat', ...(chat.folder ? [make('small', '', chat.folder)] : []));
    button.type = 'button';
    if (chat.open) button.setAttribute('aria-current', 'true');
    button.addEventListener('click', async () => { $('sheet').close(); if (!chat.open && await act({ t: 'open', id: chat.id })) scrollTo(0, document.documentElement.scrollHeight); });
    return button;
  }), ...(head.model ? [make('p', 'note', 'Model: ' + head.model)] : []));
});
$('sheetclose').addEventListener('click', () => $('sheet').close());
$('stop').addEventListener('click', () => act({ t: 'stop' }));
$('goalbutton').addEventListener('click', () => act({ t: head.goal.active ? 'pause' : 'resume' }));
$('text').addEventListener('input', () => { const box = $('text'); box.style.height = 'auto'; box.style.height = box.scrollHeight + 2 + 'px'; buttons(); });
$('write').addEventListener('submit', async event => {
  event.preventDefault();
  const text = $('text').value.trim();
  if (text && await act({ t: 'send', text })) { $('text').value = ''; $('text').style.height = 'auto'; buttons(); scrollTo(0, document.documentElement.scrollHeight); }
});

/** This phone is not connected (any more). */
function out(words = 'In Yardcat, open Workplace, click Remote control, and scan the code with this phone.') {
  forget();
  revision = 0; head = null; asked = 0; cards.clear(); shown.clear();
  for (const id of ['cards', 'ask']) $(id).replaceChildren();
  for (const id of ['ask', 'goal', 'write', 'chat']) $(id).hidden = true;
  if ($('sheet').open) $('sheet').close();
  say('Scan the code', words, true);
}

const nameOfPhone = () => {
  const agent = navigator.userAgent;
  const device = /iPhone/.test(agent) ? 'iPhone' : /iPad/.test(agent) ? 'iPad' : /Android/.test(agent) ? 'Android phone' : /Mac OS/.test(agent) ? 'Mac or iPad' : /Windows/.test(agent) ? 'Windows PC' : 'Phone';
  const browser = /Firefox|FxiOS/.test(agent) ? 'Firefox' : /EdgA?|EdgiOS/.test(agent) ? 'Edge' : /SamsungBrowser/.test(agent) ? 'Samsung Internet' : /CriOS|Chrome/.test(agent) ? 'Chrome' : /Safari/.test(agent) ? 'Safari' : '';
  return browser ? `${device} (${browser})` : device;
};

const sleep = time => new Promise(done => setTimeout(done, time));
async function watch() {
  for (let failed = 0; ;) {
    try {
      const news = await ask({ t: 'watch', rev: revision }, 35000);
      if (news.head) drawAll(news); else if (!connected && head) say(TITLES[head.mood], head.words, false);
      failed = 0;
    } catch (error) {
      if (error instanceof Unpaired) return out();
      if (++failed > 1) say('Not connected', 'Is your computer on, with remote control on, and is this phone in the same network?', true);
      await sleep(Math.min(8000, 500 * 2 ** failed));
    }
  }
}

async function start() {
  const code = location.hash.slice(1);
  // Out of the address at once, so that it is not in the history, in a bookmark or on a screenshot.
  if (code) history.replaceState(null, '', location.pathname);
  $('shape').setAttribute('d', SLEEPING); $('eyes').setAttribute('d', 'M15 20h34v26H40v9H24v-9H15z');
  if (code) {
    try { await pair(code, nameOfPhone()); }
    catch (error) {
      // A code that was used already is no loss when this tab is still connected from before.
      if (!resume()) return out(error instanceof Unpaired ? 'This code was used already or ran out. Make a new one in Yardcat and scan it.' : error.message.startsWith('Five') ? error.message : 'Your computer did not answer. Is this phone in the same network?');
    }
  } else if (!resume()) return out();
  for (const id of ['write', 'chat']) $(id).hidden = false;
  watch();
}
addEventListener('hashchange', () => { if (location.hash.length > 1) location.reload(); });
start();
