import { h, icon, iconButton, choice, store, toast, getJson, post, latest, warm, hue, sendProgress, forgetProgress, forgetBooks } from './util.js';
import { Reader } from './reader.js';

const app = document.getElementById('app');
let lib = store.get('library', null), raw = '', reader = null, scrolls = {}, view = null, shownPath = null;
history.scrollRestoration = 'manual';

/* ---------- data ---------- */
let pollTimer, failed = false;
async function refresh() {
  clearTimeout(pollTimer);
  try {
    const r = await fetch('/api/library');
    if (!r.ok) throw 0;
    const text = await r.text();
    failed = false;
    if (text !== raw) { raw = text; lib = JSON.parse(text); store.set('library', lib); if (!reader) render(true); }
    // Library pages keep themselves current. An unchanged library costs one tiny "not modified" reply.
    if (!document.hidden && !reader) pollTimer = setTimeout(refresh, lib.indexing ? 1500 : 5000);
  } catch {
    if (!failed) toast('Can’t reach the PC. Check that Manga Reader is running there.');
    failed = true; pollTimer = setTimeout(refresh, 5000);
    if (!lib) app.replaceChildren(h('div', { class: 'empty' }, h('h1', {}, 'Can’t reach the PC'), h('p', {}, 'Start Manga Reader on the PC and check that this device is on your home Wi‑Fi. This page keeps trying.')));
  }
}
document.addEventListener('visibilitychange', () => { if (!document.hidden) { sendProgress(); refresh(); } });

/* ---------- navigation ---------- */
function go(path, replace) {
  if (!reader && shownPath) scrolls[shownPath] = scrollY;
  history[replace ? 'replaceState' : 'pushState']({ in: true }, '', path);
  route(false);
}
addEventListener('popstate', () => { if (!reader && shownPath) scrolls[shownPath] = scrollY; route(true); });
document.addEventListener('click', e => {
  const a = e.target.closest?.('a[data-go]');
  if (!a || e.metaKey || e.ctrlKey || e.shiftKey) return;
  e.preventDefault(); go(a.getAttribute('href'));
});
const link = (href, props, ...kids) => h('a', { href, 'data-go': true, ...props }, ...kids);

function route(back) {
  const [, page, id] = location.pathname.split('/');
  if (page === 'read' && id) {
    if (reader) { if (reader.info?.id !== id) reader.open(id); return; }
    reader = new Reader({
      close: series => {
        // Go back if we came from inside the app; otherwise the book was opened by its address.
        if (history.state?.in) history.back(); else go('/s/' + series, true);
      },
      replace: b => history.replaceState(history.state, '', '/read/' + b),
    });
    app.hidden = true;
    reader.open(id);
    return;
  }
  if (reader) {
    reader.destroy(); reader = null; app.hidden = false;
    document.title = 'Manga Reader';
    sendProgress().then(refresh);
  }
  render(false);
  scrollTo(0, back ? scrolls[location.pathname] || 0 : 0);
}

/* ---------- pieces ---------- */
function cover(s, eager) {
  const text = () => h('div', { class: 'nocover', style: `--h:${hue(s.t)}` }, h('span', {}, s.t));
  if (s.cv === '') return text();
  if (s.cv == null) return h('div', { class: 'nocover wait' });
  const img = h('img', { src: `/c/${s.id}/${s.cv}`, alt: '', loading: eager ? 'eager' : 'lazy', decoding: 'async', draggable: 'false' });
  img.onerror = () => img.replaceWith(text());
  return img;
}
const count = s => s.n === 1 ? '1 book' : s.n + ' parts';
const card = (s, eager) => link('/s/' + s.id, { class: 'card' },
  h('div', { class: 'cover' }, cover(s, eager), s.done > 0 && s.done < s.n ? h('span', { class: 'badge' }, `${s.n - s.done} left`) : s.done === s.n ? h('span', { class: 'badge done' }, icon('check')) : null),
  h('div', { class: 'name' }, s.t), h('div', { class: 'sub' }, s.a || count(s)));

const resumeCard = s => link('/read/' + s.cur, { class: 'card' },
  h('div', { class: 'cover' }, cover(s, true), h('span', { class: 'bar' }, h('i', { style: `width:${Math.max(3, s.f * 100)}%` }))),
  h('div', { class: 'name' }, s.t), h('div', { class: 'sub' }, s.n === 1 ? `${Math.round(s.f * 100)}% read` : s.ct));

const plural = (n, w) => `${n} ${w}${n === 1 ? '' : 's'}`;

function topbar() {
  const at = location.pathname;
  const tab = (href, name) => link(href, { class: 'tab', 'aria-current': at === href ? 'page' : null }, name);
  return h('header', { class: 'top' }, h('div', { class: 'in' },
    h('nav', { class: 'tabs', 'aria-label': 'Library' }, tab('/', 'Home'), lib.categories.map(c => tab('/in/' + c.id, c.name))),
    link('/search', { class: 'ib', 'aria-label': 'Search', 'aria-current': at === '/search' ? 'page' : null }, icon('search'))));
}

/** Adds cards in batches as you scroll, so a library of thousands opens as fast as a small one. */
const drawn = {};
function fillGrid(grid, list) {
  const path = location.pathname; let n = 0;
  const end = h('i', { style: 'grid-column:1/-1;height:1px' });
  const add = to => { end.before(...list.slice(n, to).map((s, i) => card(s, n + i < 12))); n = Math.min(to, list.length); drawn[path] = n; if (n >= list.length) { io.disconnect(); end.remove(); } };
  const io = new IntersectionObserver(e => { if (e.some(x => x.isIntersecting)) add(n + 60); }, { rootMargin: '1800px' });
  grid.replaceChildren(end); add(Math.max(48, drawn[path] || 0));          // coming back restores what was already on screen
  if (n < list.length) io.observe(end);
  return io;
}

/* ---------- screens ---------- */
function home() {
  const reading = lib.series.filter(s => s.cur && s.last).sort((a, b) => b.last - a.last);
  const [now, ...rest] = reading;
  reading.slice(0, 3).forEach(s => warm(s.cur));
  if (!lib.series.length) return emptyLibrary();
  return h('main', {},
    now && h('section', { class: 'now' },
      now.cv && h('div', { class: 'glow', style: `background-image:url(/c/${now.id}/${now.cv})` }),
      link('/s/' + now.id, { class: 'cover', 'aria-label': now.t }, cover(now, true)),
      h('div', { class: 'info' }, h('h1', {}, now.t), h('p', {}, now.n === 1 ? now.a || `${Math.round(now.f * 100)}% read` : now.ct),
        h('span', { class: 'bar' }, h('i', { style: `width:${Math.max(2, now.f * 100)}%` })),
        link('/read/' + now.cur, { class: 'btn main' }, now.f > 0 ? 'Continue reading' : 'Read next'))),
    rest.length > 0 && row('Continue reading', null, rest.slice(0, 20).map(resumeCard)),
    lib.categories.map(c => {
      const list = lib.series.filter(s => s.c === c.id).sort((a, b) => b.add - a.add || a.t.localeCompare(b.t));
      return list.length > 0 && row(c.name, '/in/' + c.id, list.slice(0, 20).map(s => card(s)), list.length);
    }));
}
const row = (title, href, cards, n) => h('section', { class: 'row' },
  h('div', { class: 'head' }, h('h2', {}, title), href && link(href, { class: 'more' }, `See all ${n}`)),
  h('div', { class: 'scroller' }, cards));

const emptyLibrary = () => h('main', {}, h('div', { class: 'empty' },
  h('h1', {}, 'Your library is empty'),
  h('p', {}, 'On the PC, copy books into the folder for their category. They show up here by themselves.'),
  h('p', { class: 'path' }, lib.folder),
  h('p', {}, 'PDF, EPUB, CBZ and ZIP files work, and so do folders of images. Put each series in its own folder, with one file or folder per chapter or volume.')));

let sortBy = store.get('sort', 'title'), show = 'all';
function category(id) {
  const c = lib.categories.find(x => x.id === id);
  if (!c) return missing('This category is no longer in the library.');
  const grid = h('div', { class: 'grid' });
  const all = lib.series.filter(s => s.c === id);
  let more;
  const fill = () => {
    const pass = { all: () => true, reading: s => s.last && s.done < s.n, unread: s => !s.last && !s.done, finished: s => s.done === s.n }[show];
    const by = { title: (a, b) => a.t.localeCompare(b.t, undefined, { numeric: true }), added: (a, b) => b.add - a.add, read: (a, b) => b.last - a.last }[sortBy];
    const list = all.filter(pass).sort(by);
    more?.disconnect(); more = fillGrid(grid, list);
    if (!list.length) grid.append(h('p', { class: 'none' }, all.length ? 'Nothing here matches that filter.' : `Nothing here yet. Copy books into the “${c.name}” folder on the PC.`));
  };
  fill();
  return h('main', {}, h('div', { class: 'head big' }, h('h1', {}, c.name), h('span', { class: 'sub' }, all.length)),
    h('div', { class: 'tools' },
      choice([['all', 'All'], ['reading', 'Reading'], ['unread', 'Unread'], ['finished', 'Finished']], show, v => { show = v; delete drawn[location.pathname]; fill(); }),
      h('label', { class: 'select' }, icon('sort'), h('select', { 'aria-label': 'Sort by', onchange: e => { sortBy = e.target.value; store.set('sort', sortBy); fill(); } },
        [['title', 'Title'], ['added', 'Recently added'], ['read', 'Recently read']].map(([v, t]) => h('option', { value: v, selected: v === sortBy }, t))))),
    grid);
}


function search() {
  const grid = h('div', { class: 'grid' });
  const fold = s => s.normalize('NFKD').replace(/\p{M}/gu, '').toLowerCase();
  const index = lib.series.map(s => [fold(s.t + ' ' + (s.a || '')), s]);
  const run = q => {
    store.set('q', q);
    const words = fold(q).split(/\s+/).filter(Boolean);
    const hits = words.length ? index.filter(([t]) => words.every(w => t.includes(w))).map(x => x[1]) : [];
    grid.replaceChildren(...hits.slice(0, 200).map(s => card(s, true)));
    if (words.length && !hits.length) grid.append(h('p', { class: 'none' }, `No title or author matches “${q}”.`));
  };
  const q = h('input', { type: 'search', placeholder: 'Title or author', 'aria-label': 'Search the library', autocomplete: 'off', autocorrect: 'off', spellcheck: 'false', oninput: e => run(e.target.value) });
  q.value = store.get('q', ''); run(q.value);
  setTimeout(() => q.focus(), 0);
  return h('main', {}, h('div', { class: 'searchbox' }, icon('search'), q), grid);
}

const missing = msg => h('main', {}, h('div', { class: 'empty' }, h('h1', {}, 'Not found'), h('p', {}, msg), link('/', { class: 'btn' }, 'Go to Home')));

const details = new Map();
let newestFirst = store.get('newestFirst', false);
function series(id) {
  const s = lib.series.find(x => x.id === id);
  if (!s) return missing('This series is no longer in the library.');
  const list = h('div', { class: 'chapters' });
  const about = h('p', { class: 'about' });
  const meta = h('p', { class: 'sub' }, [s.a, count(s)].filter(Boolean).join(' · '));
  const actions = h('div', { class: 'actions' });

  const draw = d => {
    const books = d.books.map(b => { const l = latest(b.id, { t: b.last || 0 }); return l.f != null ? { ...b, f: l.f, done: b.done || l.f >= 0.999, last: l.t } : b; });
    const cur = books.filter(b => b.last && !(b.f >= 0.999)).sort((a, b) => b.last - a.last)[0];
    const lastDone = books.filter(b => b.last && b.f >= 0.999).sort((a, b) => b.last - a.last)[0];
    const after = lastDone && books[books.indexOf(lastDone) + 1];
    const target = (cur && (!lastDone || cur.last > lastDone.last) ? cur : after || cur) || books.find(b => !b.done && !b.err) || books[0];
    if (!target.err) warm(target.id, 4);
    const allDone = books.every(b => b.done);
    if (books.every(b => b.err)) actions.replaceChildren(); else actions.replaceChildren(
      link('/read/' + target.id, { class: 'btn main' }, cur || lastDone ? (allDone && !cur ? 'Read again' : 'Continue ' + (books.length > 1 ? target.t.split(':')[0] : 'reading')) : 'Start reading'),
      h('button', { class: 'btn', onclick: () => mark(books, !allDone) }, allDone ? 'Mark all unread' : books.length > 1 ? 'Mark all read' : 'Mark as read'));
    about.textContent = d.about || '';
    about.onclick = () => about.classList.toggle('open');

    const mark = async (bs, done) => {
      try { await sendProgress(); await post('/api/mark', { books: bs.map(b => b.id), done }); } catch { toast('Can’t reach the PC, so nothing was changed.'); return; }
      bs.forEach(b => forgetProgress(b.id)); forgetBooks();
      load(); refresh();
    };
    const groups = new Map();
    for (const b of books) { if (!groups.has(b.g)) groups.set(b.g, []); groups.get(b.g).push(b); }
    const order = x => newestFirst ? [...x].reverse() : x;
    list.replaceChildren(
      h('div', { class: 'head' }, h('h2', {}, d.cat.kind === 'text' ? 'Books' : books.every(b => /^Volume \d/.test(b.t)) ? 'Volumes' : 'Chapters'),
        books.length > 1 && h('button', { class: 'more', onclick: () => { newestFirst = !newestFirst; store.set('newestFirst', newestFirst); draw(d); } }, icon('sort'), newestFirst ? 'Newest first' : 'Oldest first')),
      ...order([...groups]).map(([g, bs]) => h('section', {}, g && h('h3', {}, g.replaceAll('/', ' · ')),
        h('ul', {}, order(bs).map(b => {
          const left = b.err ? b.err : b.f > 0 && b.f < 0.999 ? (b.k === 'text' || !b.n ? `${Math.round(b.f * 100)}% read` : `Page ${Math.max(1, Math.round(b.f * b.n))} of ${b.n}`) : b.k === 'pages' ? plural(b.n, 'page') : '';
          return h('li', { class: b.done ? 'read' : '' },
            b.err ? h('div', { class: 'ch bad' }, h('span', { class: 't' }, b.t), h('span', { class: 'sub' }, left))
              : link('/read/' + b.id, { class: 'ch' }, h('span', { class: 't' }, b.t), h('span', { class: 'sub' }, left), b.f > 0 && b.f < 0.999 && h('span', { class: 'bar' }, h('i', { style: `width:${b.f * 100}%` }))),
            !b.err && h('button', { class: 'tick', 'aria-pressed': String(!!b.done), 'aria-label': (b.done ? 'Mark unread: ' : 'Mark read: ') + b.t, onclick: () => mark([b], !b.done) }, icon('check')));
        })))));
  };
  const load = () => getJson('/api/series/' + id).then(d => { details.set(id, d); draw(d); }, e => { if (!details.has(id)) list.replaceChildren(h('p', { class: 'none' }, e.message)); });
  if (details.has(id)) draw(details.get(id));
  load();
  return h('main', { class: 'series' },
    s.cv && h('div', { class: 'glow', style: `background-image:url(/c/${s.id}/${s.cv})` }),
    h('div', { class: 'hero' }, h('div', { class: 'cover' }, cover(s, true)),
      h('div', { class: 'info' }, h('h1', {}, s.t), meta, about, actions)),
    list);
}

function render(keep) {
  if (!lib) return;
  const path = location.pathname, [, page, id] = path.split('/');
  // A background refresh must not take the keyboard away or close a menu mid-tap.
  if (keep && shownPath === path && (page === 'search' || document.activeElement?.tagName === 'SELECT')) return;
  view = page === 'in' ? category(id) : page === 's' ? series(id) : page === 'search' ? search() : home();
  const old = [...document.querySelectorAll('.scroller')].map(x => x.scrollLeft), same = shownPath === path;
  const y = scrollY;
  app.replaceChildren(topbar(), view, lib.indexing ? h('div', { class: 'indexing' }, `Adding ${plural(lib.indexing, 'book')}…`) : '');
  if (same) { document.querySelectorAll('.scroller').forEach((x, i) => { x.scrollLeft = old[i] || 0; }); if (keep) scrollTo(0, y); }
  shownPath = path;
  document.querySelector('.tab[aria-current]')?.scrollIntoView({ block: 'nearest', inline: 'center' });
}

route(true);
refresh();
