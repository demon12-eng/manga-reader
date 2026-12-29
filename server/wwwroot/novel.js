// Kindle-style pages for EPUB novels. Each section flows into columns, and turning a page slides the columns.
import { h, choice, store, toast, clamp } from './util.js';
import { gestures } from './gesture.js';

const FONTS = { serif: 'ui-serif, "New York", Georgia, "Hiragino Mincho ProN", serif', charter: 'Charter, Georgia, serif', palatino: 'Palatino, "Palatino Linotype", serif', sans: '-apple-system, system-ui, "Hiragino Sans", sans-serif' };
const THEMES = { white: ['#ffffff', '#1b1b1c'], sepia: ['#f4e9d5', '#3f3222'], gray: ['#38393c', '#dcdad6'], black: ['#000000', '#b8b6b1'] };
const CSS = `
:host{display:block} .clip{position:absolute;top:0;left:0}
.flow{position:relative;height:100%;column-fill:auto;overflow-wrap:break-word;-webkit-hyphens:auto;hyphens:auto;widows:2;orphans:2}
.flow *{color:inherit!important;background:none!important;max-width:100%}
.flow p,.flow div,.flow li,.flow blockquote,.flow dd{line-height:inherit!important}
.flow.just p{text-align:justify} p{margin:0 0 .7em} h1,h2,h3,h4{line-height:1.25!important;break-after:avoid;-webkit-hyphens:none;hyphens:none;margin:1.2em 0 .7em} h1{font-size:1.7em} h2{font-size:1.4em} h3{font-size:1.15em}
img{height:auto;max-width:100%!important;max-height:var(--ih)!important;object-fit:contain;break-inside:avoid;vertical-align:middle} img.pic{display:block;margin:0 auto .6em;width:auto}
figure{margin:1em 0;break-inside:avoid} a.link,a[data-s]{text-decoration:underline;text-decoration-thickness:1px;text-underline-offset:.18em;text-decoration-color:color-mix(in srgb,currentColor 45%,transparent)}
table{border-collapse:collapse;font-size:.9em} td,th{padding:.2em .5em;vertical-align:top} pre{white-space:pre-wrap} blockquote{margin:1em 1.6em} hr{border:0;border-top:1px solid currentColor;opacity:.4;margin:1.5em 20%} rt{font-size:.5em}
.v .flow{writing-mode:vertical-rl;-webkit-text-orientation:mixed;text-orientation:mixed} .v .flow p{margin:0} .v img{max-height:100%!important;max-width:var(--iw)!important;width:auto}`;

export class Novel {
  constructor(reader, info, start) {
    Object.assign(this, { reader, info });
    this.o = { size: 20, font: 'serif', line: 1.6, margin: 1, theme: 'sepia', just: true, cols: 'auto', ...store.get('novel', {}) };
    this.v = !!info.vertical; this.sign = this.v ? -1 : 1;
    this.N = info.sections.length; this.total = info.sections.reduce((a, b) => a + b, 0) || 1;
    this.before = []; info.sections.reduce((a, b, i) => (this.before[i] = a, a + b), 0);
    this.s = start === 'end' ? this.N - 1 : clamp(start.p, 0, this.N - 1);
    this.want = start === 'end' ? { end: true } : { c: start.o || 0 };
    this.track = h('div', { class: 'track' });
    this.fl = h('span'); this.fr = h('span');
    this.el = h('div', { class: 'stage' }, this.track, h('div', { class: 'foot' }, this.fl, this.fr));
    this.secs = new Map(); this.html = new Map(); this.page = 0; this.trail = [];
    this.el.selecting = () => { const s = getSelection(); return s && !s.isCollapsed && s.rangeCount > 0; };
    gestures(this.el, {
      tap: (x, y, e) => this.tap(x, y, e),
      begin: () => { this.track.style.transition = 'none'; },
      drag: dx => { if (!this.v && !this.over) this.slide(-this.page * this.step + dx * ((dx > 0 && this.page === 0 && this.s === 0) ? .25 : 1)); },
      end: (dx, dy, v) => { const go = Math.abs(dx) > this.W * .16 || Math.abs(v) > .35 && Math.abs(dx) > 20; if (go) this.turn(-Math.sign(dx) * this.sign, !this.v); else this.settle(true); },
    });
    this.el.addEventListener('wheel', e => { e.preventDefault(); const t = Date.now(); if (t - (this.wt || 0) < 220 || Math.abs(e.deltaY) + Math.abs(e.deltaX) < 8) return; this.wt = t; this.turn(Math.sign(Math.abs(e.deltaY) > Math.abs(e.deltaX) ? e.deltaY : e.deltaX)); }, { passive: false });
  }

  /* ---- layout ---- */
  geometry() {
    const cs = getComputedStyle(document.documentElement), px = n => parseFloat(cs.getPropertyValue(n)) || 0;
    this.W = this.el.clientWidth; const H = this.el.clientHeight;
    const safe = h('div', { style: 'position:fixed;visibility:hidden;padding:env(safe-area-inset-top,0px) 0 env(safe-area-inset-bottom,0px)' }); document.body.append(safe);
    const s = getComputedStyle(safe), st = parseFloat(s.paddingTop) || 0, sb = parseFloat(s.paddingBottom) || 0; safe.remove(); void px;
    const two = !this.v && (this.o.cols === '2' || this.o.cols === 'auto' && this.W > H * 1.05 && this.W > 900);
    let m = Math.round(clamp(this.W * [.045, .08, .13][this.o.margin], 18, 200));
    // Lines longer than about 75 letters are tiring, so a wide single column gets wider margins.
    if (!two && !this.v) m = Math.max(m, Math.floor((this.W - this.o.size * 38) / 2));
    this.n = two ? 2 : 1; this.gap = two ? Math.min(2 * m, 96) : 2 * m; this.m = m;
    this.colW = Math.floor((this.W - 2 * m - (this.n - 1) * this.gap) / this.n);
    this.cw = this.colW * this.n + (this.n - 1) * this.gap;
    this.top = Math.round(st + Math.max(30, H * .045)); this.ch = Math.floor(H - this.top - sb - Math.max(44, H * .055));
    this.step = this.v ? this.ch + this.gap : this.cw + this.gap;
    this.el.style.setProperty('--m', m + 'px');
  }

  async relayout() {
    // Keep the exact word the reader was on: taking it from each new layout would drift back a little every time.
    if (this.ready) this.want = { c: this.mark = this.place().o };
    const [bg, ink] = THEMES[this.o.theme]; this.reader.el.style.setProperty('--page', bg); this.reader.el.style.setProperty('--ink', ink);
    this.geometry(); this.secs.forEach(x => x.el.remove()); this.secs.clear(); this.ready = false;
    await this.show(this.s, this.want, true);
  }

  text(i) {
    if (!this.html.has(i)) {
      const p = fetch(`/x/${this.info.id}/${this.info.v}/${i}`).then(r => { if (!r.ok) throw 0; return r.text(); });
      this.html.set(i, p); p.catch(() => this.html.delete(i));
    }
    return this.html.get(i);
  }

  async section(i) {
    if (i < 0 || i >= this.N) return null;
    if (this.secs.has(i)) return this.secs.get(i);
    const geo = this.step + '|' + this.cw + JSON.stringify(this.o), html = await this.text(i);
    if (this.dead || geo !== this.step + '|' + this.cw + JSON.stringify(this.o)) return null;
    if (this.secs.has(i)) return this.secs.get(i);
    const el = h('div', { class: 'sec', style: `top:${this.top}px;left:${this.m}px;width:${this.cw}px;height:${this.ch}px` });
    const root = el.attachShadow({ mode: 'open' });
    // Built from text the PC has already stripped down to plain, script-free markup.
    root.innerHTML = `<style>${CSS}</style><style></style><div class="${this.v ? 'v' : ''}"><div class="flow book ${this.o.just ? 'just' : ''}">${html}</div></div>`;
    root.querySelectorAll('style')[1].textContent = this.info.css || '';
    const flow = root.querySelector('.flow');
    flow.style.cssText = `width:${this.cw}px;height:${this.ch}px;font:${this.o.size}px/${this.o.line} ${FONTS[this.o.font]};column-gap:${this.gap}px;--ih:${this.ch - 8}px;--iw:${this.cw - 8}px;` + (this.v ? `column-width:${this.ch}px` : `column-count:${this.n}`);
    this.track.append(el);
    const sec = { i, el, root, flow };
    const len = this.v ? flow.scrollHeight : flow.scrollWidth, one = this.v ? this.ch : this.colW;
    sec.pages = Math.max(1, Math.ceil(Math.round((len + this.gap) / (one + this.gap)) / this.n));
    this.secs.set(i, sec);
    return sec;
  }

  async show(i, want, keep) {
    let sec;
    try { sec = await this.section(i); } catch { if (!this.dead) this.reader.problem('Can’t reach the PC, so this chapter didn’t load.', this.info.id); return; }
    if (!sec || this.dead) return;
    this.s = i;
    let p = 0;
    if (want.end) p = sec.pages - 1;
    else if (want.f) p = this.pageOfId(sec, want.f);
    else if (want.r != null) p = Math.floor(want.r * sec.pages);
    else if (want.c < 0) p = Math.floor(-want.c * sec.pages);
    else if (want.c > 0) p = this.pageOfChar(sec, want.c);
    this.page = clamp(p, 0, sec.pages - 1); this.ready = true;
    this.arrange(); this.settle(false); this.report(keep); this.around();
  }
  /** Lines the neighbours up so sliding off one section runs straight into the next. */
  arrange() {
    const cur = this.secs.get(this.s); if (!cur) return;
    const put = (x, at) => { x.el.style.transform = this.v ? `translateY(${at}px)` : `translateX(${at}px)`; };
    put(cur, 0);
    for (const x of this.secs.values()) if (Math.abs(x.i - this.s) > 1) { x.el.remove(); this.secs.delete(x.i); }
    const a = this.secs.get(this.s - 1), b = this.secs.get(this.s + 1);
    if (a) put(a, -a.pages * this.step); if (b) put(b, cur.pages * this.step);
  }
  async around() {
    const at = this.s;
    await new Promise(r => setTimeout(r, 30));
    for (const i of [at + 1, at - 1]) { try { await this.section(i); } catch { /* retried on turning */ } if (this.dead || this.s !== at) return; this.arrange(); }
    if (at + 2 < this.N) this.text(at + 2).catch(() => {});
  }

  slide(x) { this.track.style.transform = this.v ? `translate3d(0,${x}px,0)` : `translate3d(${x}px,0,0)`; }
  settle(anim) { this.track.style.transition = anim ? 'transform .22s cubic-bezier(.22,.8,.24,1)' : 'none'; this.slide(-this.page * this.step); }

  /* ---- finding text: the saved place is a letter, not a page, so it survives any font size ---- */
  nodes(sec) {
    if (sec.nodes) return sec.nodes;
    const w = document.createTreeWalker(sec.flow, NodeFilter.SHOW_TEXT, { acceptNode: n => n.data.trim() && n.parentNode.localName !== 'rt' ? 1 : 2 });
    const list = []; let c = 0;
    while (w.nextNode()) { list.push({ n: w.currentNode, c }); c += w.currentNode.data.length; }
    sec.chars = c; return (sec.nodes = list);
  }
  pageOfRect(sec, r) { const f = sec.flow.getBoundingClientRect(); return clamp(Math.floor(((this.v ? r.top - f.top : r.left - f.left) + 2) / this.step), 0, sec.pages - 1); }
  pageAt(sec, node, off) { const r = document.createRange(); r.setStart(node, off); r.setEnd(node, Math.min(node.data.length, off + 1)); const b = r.getClientRects()[0]; return b ? this.pageOfRect(sec, b) : -1; }
  solid(node, off, d) { while (off >= 0 && off < node.data.length && /\s/.test(node.data[off])) off += d; return clamp(off, 0, node.data.length - 1); }
  pageOfChar(sec, c) { const ns = this.nodes(sec); if (!ns.length) return 0; let i = ns.length - 1; while (i > 0 && ns[i].c > c) i--; return Math.max(0, this.pageAt(sec, ns[i].n, this.solid(ns[i].n, clamp(c - ns[i].c, 0, ns[i].n.data.length - 1), 1))); }
  charOfPage(sec, p) {
    if (p === 0) return 0;
    const ns = this.nodes(sec); if (!ns.length) return -(p + .5) / sec.pages;
    let lo = 0, hi = ns.length - 1;
    while (lo < hi) { const m = (lo + hi) >> 1, n = ns[m].n; if (this.pageAt(sec, n, this.solid(n, n.data.length - 1, -1)) >= p) hi = m; else lo = m + 1; }
    const { n, c } = ns[lo]; let a = 0, b = n.data.length - 1;
    while (a < b) { const m = (a + b) >> 1; if (this.pageAt(sec, n, this.solid(n, m, 1)) >= p) b = m; else a = m + 1; }
    a = this.solid(n, a, 1);
    return this.pageAt(sec, n, a) === p ? c + a : -(p + .5) / sec.pages;       // a page with only a picture
  }
  pageOfId(sec, id) { const e = sec.root.getElementById(id); if (!e) return 0; let r = e.getClientRects()[0]; if (!r) { const g = document.createRange(); g.selectNode(e); r = g.getClientRects()[0]; } return r ? this.pageOfRect(sec, r) : 0; }

  /* ---- moving ---- */
  async turn(d, anim = this.reader.prefs.slideTaps && !this.v) {
    if (!this.ready) return;
    if (this.over) { if (d > 0) { if (this.info.next) this.reader.chapter(1); } else { this.over.remove(); this.over = null; } return; }
    const cur = this.secs.get(this.s), p = this.page + d;
    if (p >= 0 && p < cur.pages) { this.page = p; this.settle(anim); this.report(); return; }
    const i = this.s + d;
    if (i < 0) { this.settle(true); this.reader.chapter(-1, 'end'); return; }
    if (i >= this.N) { this.settle(true); this.over = h('div', { style: 'position:absolute;inset:0;background:var(--page);z-index:2' }, this.reader.endCard()); this.el.append(this.over); return; }
    const to = this.secs.get(i);
    if (!to) { await this.show(i, d > 0 ? { c: 0 } : { end: true }); return; }
    // Re-base on the new section without a visible jump, then finish the slide.
    const x = this.offset();
    this.s = i; this.page = d > 0 ? 0 : to.pages - 1; this.arrange();
    if (anim) { this.track.style.transition = 'none'; this.slide(x + (d > 0 ? cur.pages : -to.pages) * this.step); void this.track.offsetWidth; }
    this.settle(anim); this.report(); this.around();
  }
  offset() { const t = getComputedStyle(this.track).transform; const m = t === 'none' ? null : new DOMMatrix(t); return m ? (this.v ? m.m42 : m.m41) : 0; }

  tap(x, y, e) {
    const s = getSelection(); if (s && !s.isCollapsed) { s.removeAllRanges(); return; }
    const a = e.composedPath().find(n => n.localName === 'a');
    if (a?.dataset.s != null) { this.trail.push({ s: this.s, page: this.page }); this.jump(+a.dataset.s, a.dataset.f ? { f: a.dataset.f } : { c: 0 }); toast('Followed a link', 'Go back', () => { const b = this.trail.pop(); if (b) this.jump(b.s, { r: (b.page + .5) / (this.secs.get(b.s)?.pages || 1), p: b.page }); }); return; }
    if (a?.href) return;
    const side = x < this.W * .32 ? -1 : x > this.W * .68 ? 1 : 0;
    if (side) { this.reader.ui(false); this.turn(side * this.sign); } else this.reader.ui();
  }
  jump(s, want) { this.over?.remove(); this.over = null; return this.show(s, want).then(() => { if (want.p != null) { this.page = clamp(want.p, 0, this.secs.get(this.s).pages - 1); this.settle(false); this.report(); } }); }

  tocHere() {
    const sec = this.secs.get(this.s), toc = this.info.toc; let at = -1, next = sec.pages;
    toc.forEach((t, i) => {
      if (t.p < this.s) { at = i; return; } if (t.p > this.s) return;
      const p = t.f ? this.pageOfId(sec, t.f) : 0;
      if (p <= this.page) at = i; else next = Math.min(next, p);
    });
    return { at, next };
  }
  report(keep) {
    if (!keep) this.mark = null;
    const sec = this.secs.get(this.s), { at, next } = this.tocHere(), last = this.s === this.N - 1 && this.page === sec.pages - 1;
    const f = last ? 1 : Math.min(.998, (this.before[this.s] + this.info.sections[this.s] * (this.page + (this.page === sec.pages - 1 ? 1 : .5)) / sec.pages) / this.total);
    const left = next - this.page - 1, name = this.info.toc[at]?.t || this.info.t;
    this.fl.textContent = left > 0 ? `${left} page${left === 1 ? '' : 's'} left in chapter` : 'Last page of chapter'; this.fr.textContent = Math.round(f * 100) + '%';
    this.toc = at;
    // Finding the exact letter can wait until the page has been drawn.
    clearTimeout(this.saveT);
    const p = this.s, page = this.page;
    this.reader.moved(null, { value: Math.round(f * 1000), max: 1000, label: Math.round(f * 100) + '%', sub: name === this.reader.info.t ? '' : name, save: false });
    this.saveT = setTimeout(() => { if (!this.dead && this.s === p && this.page === page && this.secs.has(p)) this.save(f, last); }, 120);
    this.f = f; this.last = last; this.unsaved = true;
  }
  save(f, done) { this.unsaved = false; this.reader.moved({ p: this.s, o: this.mark ??= this.charOfPage(this.secs.get(this.s), this.page), f, done }, { value: Math.round(f * 1000), max: 1000, label: Math.round(f * 100) + '%', sub: this.info.toc[this.toc]?.t }); }

  locate(v) { const c = v / 1000 * this.total; let s = this.N - 1; while (s > 0 && this.before[s] > c) s--; return { s, r: clamp((c - this.before[s]) / this.info.sections[s], 0, .9999) }; }
  seek(v) { const { s, r } = this.locate(v); this.jump(s, v >= 1000 ? { end: true } : { r }); }
  peek(v) { const { s } = this.locate(v); const t = this.info.toc.filter(x => x.p <= s).at(-1); return { page: null, label: `${Math.round(v / 10)}%${t ? ' · ' + (t.t.length > 32 ? t.t.slice(0, 31) + '…' : t.t) : ''}` }; }
  goToc(t) { this.jump(t.p, t.f ? { f: t.f } : { c: 0 }); }
  tocAt() { return this.toc; }
  here() { return []; }
  place() { const sec = this.secs.get(this.s); return { p: this.s, o: this.mark ?? (sec ? this.charOfPage(sec, this.page) : 0) }; }

  settings() {
    const set = (l, ...x) => h('div', { class: 'set' }, h('div', { class: 'l' }, l), ...x);
    const put = p => { Object.assign(this.o, p); store.set('novel', this.o); this.relayout(); };
    const size = h('span', { class: 'sub' }, this.o.size);
    const bump = d => { put({ size: clamp(this.o.size + d, 13, 40) }); size.textContent = this.o.size; };
    return [
      h('div', { class: 'set' }, h('div', { class: 'l' }, 'Text size', size), h('div', { class: 'step' }, h('button', { 'aria-label': 'Smaller text', style: 'font-size:14px', onclick: () => bump(-1) }, 'A'), h('button', { 'aria-label': 'Larger text', style: 'font-size:23px', onclick: () => bump(1) }, 'A'))),
      set('Page color', h('div', { class: 'swatches' }, Object.entries(THEMES).map(([k, [bg, ink]]) => h('button', { style: `background:${bg};color:${ink}`, 'aria-label': k[0].toUpperCase() + k.slice(1), 'aria-pressed': String(this.o.theme === k), onclick: e => { for (const b of e.currentTarget.parentNode.children) b.setAttribute('aria-pressed', String(b === e.currentTarget)); put({ theme: k }); } }, 'Aa')))),
      set('Font', choice([['serif', 'New York'], ['charter', 'Charter'], ['palatino', 'Palatino'], ['sans', 'Sans']], this.o.font, font => put({ font }))),
      set('Line spacing', choice([[1.4, 'Tight'], [1.6, 'Normal'], [1.85, 'Loose']], this.o.line, line => put({ line }))),
      set('Margins', choice([[0, 'Narrow'], [1, 'Normal'], [2, 'Wide']], this.o.margin, margin => put({ margin }))),
      !this.v && set('Columns', choice([['auto', 'Auto'], ['1', 'One'], ['2', 'Two']], this.o.cols, cols => put({ cols }))),
      !this.v && set('Edges', choice([[true, 'Justified'], [false, 'Ragged']], this.o.just, just => put({ just }))),
      set('Tapping an edge', choice([[false, 'Turns at once'], [true, 'Slides']], this.reader.prefs.slideTaps, slideTaps => this.reader.setPrefs({ slideTaps }))),
    ];
  }
  destroy() { clearTimeout(this.saveT); if (this.unsaved && this.ready && this.secs.has(this.s)) this.save(this.f, this.last); this.dead = true; this.el.remove(); }
}
