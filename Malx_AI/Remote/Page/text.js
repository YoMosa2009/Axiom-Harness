// Draws a message. Everything goes in as text, never as HTML: what a model or a file says can not become part of the page.
export function make(tag, className, ...inside) {
  const element = document.createElement(tag);
  if (className) element.className = className;
  element.append(...inside);
  return element;
}

const INLINE = /`([^`\n]+)`|\*\*([^*\n]+(?:\*[^*\n]+)*)\*\*|~~([^~\n]+)~~|\[([^\]\n]+)\]\((https?:\/\/[^\s)]+)\)|(?<![\w*])\*([^*\s][^*\n]*)\*(?![\w*])|(?<!\w)_([^_\s][^_\n]*)_(?!\w)/g;

function inline(text) {
  const parts = [];
  let at = 0;
  for (const found of text.matchAll(INLINE)) {
    if (found.index > at) parts.push(text.slice(at, found.index));
    at = found.index + found[0].length;
    const [, code, bold, gone, label, link, slanted, slanted2] = found;
    if (code) parts.push(make('code', '', code));
    else if (bold) parts.push(make('strong', '', ...inline(bold)));
    else if (gone) parts.push(make('s', '', ...inline(gone)));
    else if (link && !URL.canParse(link)) parts.push(found[0]); // No address at all: shown as it was written.
    else if (link) {
      const a = make('a', '', label);
      a.href = link; a.target = '_blank'; a.rel = 'noopener noreferrer';
      // Where it goes is said too: the words of a link can claim anything.
      parts.push(a, ' (' + new URL(link).host + ')');
    } else parts.push(make('em', '', ...inline(slanted ?? slanted2)));
  }
  if (at < text.length) parts.push(text.slice(at));
  return parts;
}

// Rows of what the agent did. A row can carry hidden detail between ⟪ and ⟫, which stays in the app.
const step = line => {
  const failed = /^[✗⊘]/.test(line);
  return make('li', failed ? 'failed' : '', (failed ? 'Failed: ' : '') + line.replace(/ ⟪.*⟫$/, '').replace(/^[✓✗⊘⋯∴]\s*/, ''));
};

function block(kind, lines) {
  const [name, ...rest] = kind.split(' ');
  if (name === 'axiom-activity') {
    const summary = rest.slice(1).join(' ') || `${lines.length} step${lines.length === 1 ? '' : 's'}`;
    const details = make('details', '', make('summary', '', summary), make('ul', 'steps', ...lines.map(step)));
    details.dataset.key = rest[0]?.replace(/^done-/, '') || 'steps';
    return details;
  }
  if (name === 'axiom-plan')
    return make('div', '', make('p', '', lines[0]?.replace(' · ', ': ') ?? ''), make('ul', 'plan', ...lines.slice(1).map(line => make('li', { '✓': 'done', '▸': 'now' }[line[0]] ?? '', line.slice(2)))));
  return make('pre', '', make('code', '', lines.join('\n')));
}

const LIST = /^(\s*)([-*+]|\d{1,3}[.)])\s+(.*)$/;

export function draw(text) {
  const out = make('div', 'text'), lines = text.replace(/\r/g, '').split('\n');
  for (let i = 0; i < lines.length;) {
    const line = lines[i];
    const fence = line.match(/^\s*(```+|~~~+)\s*(.*)$/);
    if (fence) {
      const inside = [];
      for (i++; i < lines.length && !lines[i].trim().startsWith(fence[1]); i++) inside.push(lines[i]);
      i++;
      out.append(block(fence[2].trim(), inside));
    } else if (!line.trim()) i++;
    else if (/^#{1,6}\s/.test(line)) { out.append(make('h3', '', ...inline(line.replace(/^#+\s+/, '')))); i++; }
    else if (/^\s*([-*_])(\s*\1){2,}\s*$/.test(line)) i++;
    else if (/^\s*>/.test(line)) {
      const inside = [];
      for (; i < lines.length && /^\s*>/.test(lines[i]); i++) inside.push(lines[i].replace(/^\s*>\s?/, ''));
      out.append(make('blockquote', '', ...inline(inside.join('\n'))));
    } else if (LIST.test(line)) {
      const list = make(/^\s*\d/.test(line) ? 'ol' : 'ul', '');
      if (list.tagName === 'OL') list.start = parseInt(line.trim(), 10);
      for (; i < lines.length && lines[i].trim() && !/^\s*```/.test(lines[i]); i++) {
        const item = lines[i].match(LIST);
        if (item) {
          const li = make('li', '', ...inline(item[3]));
          if (item[1].length > 1) li.style.marginLeft = '16px';
          list.append(li);
        } else list.lastChild.append(' ', ...inline(lines[i].trim()));
      }
      out.append(list);
    } else if (line.includes('|') && /^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$/.test(lines[i + 1] ?? '')) {
      const cells = row => row.trim().replace(/^\||\|$/g, '').split('|').map(cell => cell.trim());
      const table = make('table', '', make('tr', '', ...cells(line).map(cell => make('th', '', ...inline(cell)))));
      for (i += 2; i < lines.length && lines[i].includes('|'); i++) table.append(make('tr', '', ...cells(lines[i]).map(cell => make('td', '', ...inline(cell)))));
      out.append(make('div', 'scroll', table));
    } else {
      const inside = [line];
      for (i++; i < lines.length && lines[i].trim() && !/^\s*(```|~~~|#{1,6}\s|>)/.test(lines[i]) && !LIST.test(lines[i]); i++) inside.push(lines[i]);
      const p = make('p', '');
      inside.forEach((part, n) => p.append(...(n ? [document.createElement('br')] : []), ...inline(part)));
      out.append(p);
    }
  }
  return out;
}
