// Small helpers shared by every screen.

export function h(tag, props, ...kids) {
  const el = document.createElement(tag);
  for (const k in props || {}) {
    const v = props[k];
    if (v == null || v === false) continue;
    if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
    else if (k === 'class') el.className = v;
    else if (k === 'html') el.innerHTML = v;            // only ever used with the icons below
    else if (k === 'style') el.style.cssText = v;
    else el.setAttribute(k, v === true ? '' : v);
  }
  el.append(...kids.flat(9).filter(k => k != null && k !== false));
  return el;
}

const P = {
  back: '<path d="M15 5l-7 7 7 7"/>', next: '<path d="M9 5l7 7-7 7"/>',
  search: '<circle cx="11" cy="11" r="6.5"/><path d="M16 16l4.5 4.5"/>',
  list: '<path d="M8 6h12M8 12h12M8 18h12"/><path d="M4 6h.01M4 12h.01M4 18h.01"/>',
  gear: '<path d="M4 7h9M17 7h3M4 17h3M11 17h9"/><circle cx="15" cy="7" r="2"/><circle cx="9" cy="17" r="2"/>',
  text: '<path d="M3 18L8 6l5 12M4.7 14h6.6"/><path d="M15 18l3-7.5 3 7.5M16 15.5h4"/>',
  check: '<path d="M5 12.5l4.5 4.5L19 7.5"/>', close: '<path d="M6 6l12 12M18 6L6 18"/>',
  sort: '<path d="M7 5v14M7 19l-3-3M7 19l3-3M17 19V5M17 5l-3 3M17 5l3 3"/>',
  refresh: '<path d="M20 11a8 8 0 1 0-.7 4.5M20 5v6h-6"/>',
};
export const icon = n => h('span', { class: 'icon', 'aria-hidden': 'true', html: `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${P[n]}</svg>` });
export const iconButton = (name, label, onclick, cls = '') => h('button', { class: 'ib ' + cls, 'aria-label': label, title: label, onclick }, icon(name));

export const store = {
  get(k, d) { try { const v = localStorage.getItem(k); return v == null ? d : JSON.parse(v); } catch { return d; } },
  set(k, v) { try { localStorage.setItem(k, JSON.stringify(v)); } catch { /* storage full or off */ } },
};

let toastTimer;
export function toast(msg, action, fn) {
  const t = document.getElementById('toast');
  t.replaceChildren(h('span', {}, msg), action ? h('button', { onclick: () => { t.className = ''; fn(); } }, action) : '');
  t.className = 'on';
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { t.className = ''; }, action ? 8000 : 3200);
}

export async function getJson(url) {
  let r;
  try { r = await fetch(url); } catch { throw new Error('Can’t reach the PC. Check that Manga Reader is running there and that this device is on your home Wi‑Fi.'); }
  if (r.status === 404) throw new Error('This book is no longer in the library.');
  if (!r.ok) throw new Error((await r.json().catch(() => null))?.error || 'The PC couldn’t open this.');
  return r.json();
}
export const post = (url, body, keepalive) => fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body), keepalive });

/* ---- reading progress: kept here first, so it survives a lost connection, then sent to the PC ---- */
const local = new Map();
let pending = store.get('pending', {});
for (const k in pending) local.set(k, pending[k]);
let sendTimer, keepTimer;
const keep = () => { clearTimeout(keepTimer); keepTimer = null; store.set('pending', pending); };
export function saveProgress(id, p) {
  p.t = Date.now();
  local.set(id, p); pending[id] = p;
  keepTimer ??= setTimeout(keep, 250);             // writing on every scroll frame would cost smoothness
  clearTimeout(sendTimer); sendTimer = setTimeout(sendProgress, 700);
}
export async function sendProgress(last) {
  clearTimeout(sendTimer);
  await Promise.all(Object.entries(pending).map(async ([id, p]) => {
    try {
      const r = await post('/api/progress/' + id, p, last === true);
      if ((r.ok || r.status === 404) && pending[id]?.t === p.t) { delete pending[id]; store.set('pending', pending); }
    } catch { /* tried again with the next page or visit */ }
  }));
}
export const forgetProgress = id => { local.delete(id); delete pending[id]; store.set('pending', pending); };
export const latest = (id, server) => { const l = local.get(id); return l && (!server || l.t > (server.t || 0)) ? l : server; };
addEventListener('pagehide', () => { keep(); sendProgress(true); });
document.addEventListener('visibilitychange', () => { if (document.hidden) { keep(); sendProgress(true); } });

/* ---- books: opened ahead of time so tapping one shows it at once ---- */
const books = new Map();
export function bookInfo(id) {
  const hit = books.get(id);
  if (hit && Date.now() - hit.at < 120000) return hit.p;
  const p = getJson('/api/book/' + id);
  books.set(id, { p, at: Date.now() });
  p.catch(() => books.delete(id));
  if (books.size > 12) books.delete(books.keys().next().value);
  return p;
}
export const forgetBooks = () => books.clear();

/** One image width per device, so the PC makes each page once and the cache always hits. */
export const imageWidth = (() => {
  const need = Math.min(screen.width, screen.height) * Math.min(devicePixelRatio || 1, 2.5);
  return [828, 1200, 1640].find(w => need <= w * 1.05) || 2064;
})();
export const pageUrl = (b, i, w = imageWidth) => `/p/${b.id}/${b.v}/${i}/${w}`;
export const thumbUrl = (b, i) => `/t/${b.id}/${b.v}/${i}`;

const warmed = new Set();
export async function warm(id, count = 3) {
  try {
    const b = await bookInfo(id);
    if (b.err) return;
    if (b.k === 'text') { const s = latest(id, b.at)?.p || 0; if (!warmed.has(b.v + s)) { warmed.add(b.v + s); fetch(`/x/${b.id}/${b.v}/${s}`).catch(() => {}); } return; }
    const at = latest(id, b.at), from = at && at.f < 0.999 ? at.p : 0;
    for (let i = from; i < Math.min(from + count, b.sizes.length / 2); i++) {
      const u = pageUrl(b, i);
      if (!warmed.has(u)) { warmed.add(u); fetch(u, { priority: 'low' }).catch(() => warmed.delete(u)); }
    }
  } catch { /* only a head start */ }
}

export const clamp = (v, a, b) => Math.min(b, Math.max(a, v));
export const hue = s => { let x = 7; for (const c of s) x = (x * 31 + c.codePointAt(0)) >>> 0; return x % 360; };

/** A row of buttons where one is picked. */
export function choice(options, value, pick) {
  const el = h('div', { class: 'choice', role: 'group' }, options.map(([v, t]) => h('button', {
    'aria-pressed': String(v === value), onclick: e => { for (const b of el.children) b.setAttribute('aria-pressed', String(b === e.currentTarget)); pick(v); } }, t)));
  return el;
}
