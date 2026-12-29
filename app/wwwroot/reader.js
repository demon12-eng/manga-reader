// The frame around every kind of book: bars, contents, settings, chapter changes and saved position.
import { h, icon, iconButton, choice, store, toast, post, bookInfo, forgetBooks, saveProgress, sendProgress, latest, warm, thumbUrl, hue, clamp } from './util.js';
import { Paged } from './paged.js';
import { Strip } from './strip.js';
import { Novel } from './novel.js';


export class Reader {
  constructor(host) {
    this.host = host;
    this.prefs = { page: '#0c0c0d', slideTaps: false, sw: 800, ...store.get('reader', {}) };
    this.el = h('div', { class: 'reader ui' });
    document.body.append(this.el);
    this.build();
    this.onResize = () => { clearTimeout(this.rt); this.rt = setTimeout(() => { if (this.view) this.view.relayout(); }, 60); };
    this.onKey = e => this.key(e);
    addEventListener('resize', this.onResize); addEventListener('keydown', this.onKey);
    // Stops Safari's edge swipe, magnifier and page bounce from fighting page turns.
    this.el.addEventListener('touchstart', e => {
      if (!e.target.closest?.('.stage')) return;
      const x = e.touches[0].clientX, edge = x < 24 || x > innerWidth - 24;
      if ((edge || !this.el.classList.contains('novel')) && !e.target.closest('button, a') && e.cancelable) e.preventDefault();
    }, { passive: false });
    this.el.addEventListener('gesturestart', e => e.preventDefault());
  }

  build() {
    this.title = h('b'); this.sub = h('span'); this.where = h('span', { class: 'where' });
    this.slider = h('input', { type: 'range', min: 0, step: 1, 'aria-label': 'Position in this book' });
    this.slider.oninput = () => this.peek(+this.slider.value);
    this.slider.onchange = () => { this.peek(null); this.view?.seek(+this.slider.value); };
    this.prevBtn = iconButton('back', 'Previous chapter', () => this.step(-1));
    this.nextBtn = iconButton('next', 'Next chapter', () => this.step(1));
    this.setBtn = iconButton('gear', 'Reading settings', () => this.settings());
    this.top = h('div', { class: 'hud t' }, iconButton('back', 'Close book', () => this.close()), h('div', { class: 'names' }, this.title, this.sub), iconButton('list', 'Contents', () => this.contents()), this.setBtn);
    this.bottom = h('div', { class: 'hud b' }, this.prevBtn, this.slider, this.where, this.nextBtn);
    this.el.append(this.top, this.bottom);
  }

  async open(id, start) {
    this.closePanel();
    const ticket = this.ticket = {};
    let info;
    try { info = await bookInfo(id); if (info.err) throw new Error(info.err); }
    catch (e) { if (this.ticket === ticket) this.problem(e.message, id); return; }
    if (this.ticket !== ticket) return;
    const saved = latest(id, info.at);
    const at = start === 'end' ? 'end' : start ?? (saved && !(saved.f >= 0.999) ? { p: saved.p, o: saved.o } : { p: 0, o: 0 });
    this.view?.destroy();
    this.el.querySelector('.problem')?.remove();
    this.setBook(info);
    const Mode = info.k === 'text' ? Novel : info.dir === 'strip' ? Strip : Paged;
    this.el.classList.toggle('novel', Mode === Novel);
    this.setBtn.replaceChildren(icon(Mode === Novel ? 'text' : 'gear'));
    this.el.style.setProperty('--page', this.prefs.page);
    this.view = new Mode(this, info, at);
    this.el.prepend(this.view.el);
    this.view.relayout();
    clearTimeout(this.ht); this.ht = setTimeout(() => { if (!this.panel) this.ui(false); }, 1600);
    // Get the next chapter ready while this one is being read.
    setTimeout(() => { if (this.ticket === ticket && info.next) warm(info.next.id, 3); }, 2500);
  }

  /** Also called while scrolling from one webcomic chapter into the next. */
  setBook(info) {
    this.info = info;
    this.host.replace(info.id);
    document.title = `${info.t} · ${info.series.t}`;
    const solo = info.series.n === 1;
    this.title.textContent = info.series.t; this.baseSub = solo ? '' : info.t; this.sub.textContent = this.baseSub;
    this.el.classList.toggle('rtl', info.k === 'text' ? info.vertical : info.dir === 'rtl');
    this.rtl = this.el.classList.contains('rtl');
    this.slider.dir = this.rtl ? 'rtl' : 'ltr';
    // In a right-to-left book the next chapter lies to the left, like its pages.
    const [l, r] = this.rtl ? [info.next, info.prev] : [info.prev, info.next];
    for (const [b, to, name] of [[this.prevBtn, l, this.rtl ? 'Next' : 'Previous'], [this.nextBtn, r, this.rtl ? 'Previous' : 'Next']]) {
      b.disabled = !to; b.setAttribute('aria-label', to ? `${name}: ${to.t}` : `${name} chapter`); b.title = to ? to.t : '';
    }
  }

  /** The view reports every move here. */
  moved(p, { value, max, label, sub, save = true }) {
    this.slider.max = max; this.slider.value = value; this.where.textContent = label;
    this.sub.textContent = [this.baseSub, sub].filter(Boolean).join(' · ');
    if (save) saveProgress(this.info.id, p);
  }

  step(side) { this.chapter((side > 0) !== this.rtl ? 1 : -1); }
  chapter(dir, start) {
    const to = dir > 0 ? this.info.next : this.info.prev;
    if (to) this.open(to.id, start);
    else if (dir < 0) toast('This is the beginning.');
  }

  ui(on = !this.el.classList.contains('ui')) { clearTimeout(this.ht); this.el.classList.toggle('ui', on); }
  close() { this.host.close(this.info?.series.id || ''); }

  endCard() {
    const { next, series, t } = this.info;
    return h('div', { class: 'end' }, h('div', { class: 'box' },
      h('div', { class: 'sub' }, next ? `Finished ${series.n === 1 ? series.t : t}` : series.n === 1 ? 'The end' : 'You’re all caught up'),
      next ? [h('div', { class: 'cover' }, (() => { const i = h('img', { src: `/cb/${next.id}/${next.v}`, alt: '' }); i.onerror = () => i.replaceWith(h('div', { class: 'nocover', style: `--h:${hue(series.t)}` }, next.t)); return i; })()), h('h2', {}, next.t), h('button', { class: 'btn main', onclick: () => this.chapter(1) }, 'Read next')]
        : h('h2', {}, series.t),
      h('button', { class: 'btn', onclick: () => this.close() }, 'Close book')));
  }

  problem(msg, id) {
    this.view?.destroy(); this.view = null; this.ui(true);
    this.el.querySelector('.problem')?.remove();
    this.el.append(h('div', { class: 'problem' }, h('p', {}, msg), h('div', { class: 'actions' }, h('button', { class: 'btn main', onclick: () => this.open(id) }, 'Try again'), h('button', { class: 'btn', onclick: () => this.close() }, 'Close book'))));
  }

  peek(v) {
    this.peekEl?.remove(); this.peekEl = null;
    if (v == null || !this.view) return;
    const { page, label } = this.view.peek(v);
    const r = this.slider.getBoundingClientRect(), k = v / Math.max(1, +this.slider.max);
    const x = r.left + 13 + (this.rtl ? 1 - k : k) * (r.width - 26);
    this.peekEl = h('div', { class: 'peek', style: `left:${clamp(x, 100, innerWidth - 100)}px` }, page != null && h('img', { src: thumbUrl(this.info, page), alt: '' }), label);
    this.el.append(this.peekEl);
  }

  /* ---- side panel ---- */
  openPanel(title, body) {
    this.closePanel();
    const shade = h('div', { class: 'shade', onclick: () => this.closePanel() });
    const el = h('div', { class: 'panel', role: 'dialog', 'aria-label': typeof title === 'string' ? title : 'Contents' }, h('div', { class: 'phead' }, typeof title === 'string' ? h('h2', { style: 'font-size:19px' }, title) : title, iconButton('close', 'Close', () => this.closePanel())), body);
    this.panel = [shade, el]; this.el.append(shade, el);
  }
  closePanel() { this.panel?.forEach(x => x.remove()); this.panel = null; }

  contents() {
    const info = this.info, body = h('div', { class: 'body' });
    const tabs = [];
    if (info.toc.length > 1) tabs.push(['toc', 'Contents']);
    if (info.series.n > 1) tabs.push(['books', info.k === 'text' ? 'Books' : 'Chapters']);
    if (info.k !== 'text') tabs.push(['pages', 'Pages']);
    const item = (t, on, fn, d = 0) => h('button', { class: 'item', 'aria-current': on ? 'true' : null, style: d ? `padding-left:${d * 18}px` : '', onclick: () => { this.closePanel(); fn(); } }, t);
    const show = async which => {
      const here = this.view.here();
      if (which === 'toc') body.replaceChildren(...info.toc.map((t, i) => item(t.t, i === this.view.tocAt(), () => this.view.goToc(t), t.d)));
      if (which === 'pages') body.replaceChildren(h('div', { class: 'thumbs' }, Array.from({ length: info.sizes.length / 2 }, (_, i) => h('button', { 'aria-current': here.includes(i) ? 'true' : null, onclick: () => { this.closePanel(); this.view.goPage(i); } }, h('img', { src: thumbUrl(info, i), loading: 'lazy', decoding: 'async', alt: '' }), i + 1))));
      if (which === 'books') {
        const d = await fetch('/api/series/' + info.series.id).then(r => r.json()).catch(() => null);
        if (!d) { toast('Can’t reach the PC.'); return; }
        let g = '';
        body.replaceChildren(...d.books.flatMap(b => { const head = b.g !== g && b.g ? h('h3', {}, b.g.replaceAll('/', ' · ')) : null; g = b.g; return [head, item(b.t, b.id === info.id, () => { if (b.id !== info.id) this.open(b.id); })]; }).filter(Boolean));
      }
      body.querySelector('[aria-current]')?.scrollIntoView({ block: 'center' });
    };
    if (!tabs.length) { toast('This book has no list of chapters.'); return; }
    this.openPanel(tabs.length > 1 ? choice(tabs, tabs[0][0], show) : tabs[0][1], body);
    show(tabs[0][0]);
  }

  settings() { this.openPanel(this.info.k === 'text' ? 'Text' : 'Reading', h('div', { class: 'body' }, this.info.k === 'text' ? this.view.settings() : this.pageSettings())); }

  setPrefs(p) { Object.assign(this.prefs, p); store.set('reader', this.prefs); }
  async seriesPrefs(p) {
    const { info } = this, at = this.view.place();
    const prefs = info.prefs = { ...info.prefs, ...p };
    forgetBooks();
    try { await post('/api/prefs/' + info.series.id, prefs); } catch { toast('Can’t reach the PC, so this wasn’t saved.'); }
    if (p.dir) { const keep = !!this.panel; await this.open(info.id, at); this.ui(true); if (keep) this.settings(); }
    else this.view.relayout();
  }
  pageSettings() {
    const { info, prefs } = this, set = (l, ...x) => h('div', { class: 'set' }, h('div', { class: 'l' }, l), ...x);
    const strip = info.dir === 'strip';
    return [
      set('Direction', choice([['rtl', 'Right to left'], ['ltr', 'Left to right'], ['strip', 'Scroll']], info.dir, dir => this.seriesPrefs({ dir })), h('div', { class: 'sub' }, 'Remembered for this series on every device.')),
      !strip && set('Pages side by side', choice([['auto', 'Auto'], ['single', 'One'], ['double', 'Two']], info.prefs.layout || 'auto', layout => this.seriesPrefs({ layout })), h('div', { class: 'sub' }, 'Auto shows two pages when the screen is wider than it is tall.')),
      !strip && set('First page', choice([[false, 'On its own'], [true, 'Paired']], !!info.prefs.shift, shift => this.seriesPrefs({ shift })), h('div', { class: 'sub' }, 'Change this if two-page drawings are split across a turn.')),
      !strip && set('Tapping an edge', choice([[false, 'Turns at once'], [true, 'Slides']], prefs.slideTaps, slideTaps => this.setPrefs({ slideTaps }))),
      strip && set('Width', h('div', { class: 'step' }, h('button', { 'aria-label': 'Narrower', onclick: () => this.width(-80) }, 'Narrower'), h('button', { 'aria-label': 'Wider', onclick: () => this.width(80) }, 'Wider'))),
      set('Background', h('div', { class: 'swatches' }, [['#0c0c0d', 'Black'], ['#3a3b3f', 'Gray'], ['#ffffff', 'White']].map(([c, n]) => h('button', { style: `background:${c};color:${c === '#ffffff' ? '#222' : '#eee'}`, 'aria-pressed': String(prefs.page === c), onclick: e => { this.setPrefs({ page: c }); this.el.style.setProperty('--page', c); for (const b of e.currentTarget.parentNode.children) b.setAttribute('aria-pressed', String(b === e.currentTarget)); } }, n)))),
    ];
  }
  width(d) { this.setPrefs({ sw: clamp(Math.min(this.prefs.sw, innerWidth) + d, 320, Math.max(320, innerWidth)) }); this.view.relayout(); }

  key(e) {
    if (e.target.matches?.('input, select') && e.key !== 'Escape') return;
    if (e.key === 'Escape') { if (this.panel) this.closePanel(); else this.close(); return; }
    if (this.panel || !this.view || e.metaKey || e.ctrlKey || e.altKey) return;
    const f = this.rtl ? -1 : 1;
    const go = { ArrowRight: f, ArrowLeft: -f, ' ': e.shiftKey ? -1 : 1, PageDown: 1, PageUp: -1, ArrowDown: 1, ArrowUp: -1 }[e.key];
    if (go) { if (e.target.closest?.('button') && e.key === ' ') return; e.preventDefault(); this.ui(false); this.view.turn(go); }
    else if (e.key === 'n') this.chapter(1); else if (e.key === 'p') this.chapter(-1); else if (e.key === 'm') this.ui();
  }

  destroy() {
    this.ticket = null; clearTimeout(this.ht); clearTimeout(this.rt);
    removeEventListener('resize', this.onResize); removeEventListener('keydown', this.onKey);
    this.view?.destroy(); this.el.remove(); forgetBooks(); sendProgress();
  }
}
