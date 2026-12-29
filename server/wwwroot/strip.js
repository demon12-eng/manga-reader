// Continuous scrolling for webcomics. The next chapter joins on at the bottom by itself.
import { h, pageUrl, bookInfo, clamp } from './util.js';

export class Strip {
  constructor(reader, info, start) {
    Object.assign(this, { reader, info });
    this.box = h('div', { class: 'strip' });
    this.el = h('div', { class: 'scroll' }, this.box);
    this.parts = []; this.at = start;
    // Pictures load three screens ahead and are let go well behind, so long chapters don't fill the device's memory.
    this.io = new IntersectionObserver(es => { for (const e of es) e.isIntersecting ? this.load(e.target) : this.drop(e.target); }, { root: this.box, rootMargin: '320% 0px' });
    if (info.prev) this.box.append(h('button', { class: 'btn up', onclick: () => reader.chapter(-1, 'end') }, `Previous: ${info.prev.t}`));
    this.add(info);
    this.box.addEventListener('scroll', () => { if (!this.raf) this.raf = requestAnimationFrame(() => { this.raf = 0; this.track(); }); }, { passive: true });
    this.box.addEventListener('scroll', () => { if (Date.now() > (this.quiet || 0)) reader.ui(false); }, { passive: true });
    this.box.addEventListener('click', e => { if (!e.target.closest('button')) reader.ui(); });
  }

  add(info) {
    const pages = Array.from({ length: info.sizes.length / 2 }, (_, i) => {
      const el = h('div', { class: 'pg', style: `aspect-ratio:${info.sizes[i * 2]}/${info.sizes[i * 2 + 1]}` });
      el.b = info; el.i = i; this.io.observe(el); return el;
    });
    if (this.parts.length) this.box.append(h('div', { class: 'split' }, h('b', {}, info.t), info.series.t));
    this.box.append(...pages);
    this.parts.push({ info, pages });
    if (!info.next) { const reader = this.reader, keep = reader.info; reader.info = info; this.box.append(reader.endCard()); reader.info = keep; }
  }
  async more() {
    const { info } = this.parts[this.parts.length - 1];
    if (this.busy || !info.next) return;
    this.busy = true;
    try { const n = await bookInfo(info.next.id); if (n.err || n.k === 'text') { const e = this.reader.info; this.reader.info = { ...info, next: null }; this.box.append(this.reader.endCard()); this.reader.info = e; info.next = null; } else if (!this.dead) { this.add(n); this.measure(); } }
    catch { await new Promise(r => setTimeout(r, 3000)); }
    this.busy = false;
  }

  load(el, tries = 0) {
    if (el.firstChild) return;
    const img = new Image(); img.alt = `Page ${el.i + 1}`; img.decoding = 'async';
    img.onload = () => el.classList.add('ok');
    img.onerror = () => { img.remove(); if (!this.dead) setTimeout(() => this.load(el, tries + 1), Math.min(8000, 700 * 2 ** tries)); };
    img.src = pageUrl(el.b, el.i); el.append(img);
  }
  drop(el) { if (el.firstChild) { el.firstChild.onerror = null; el.firstChild.src = ''; el.replaceChildren(); el.classList.remove('ok'); } }

  measure() { this.flat = this.parts.flatMap(p => p.pages); this.tops = this.flat.map(e => e.offsetTop); }
  relayout() {
    const keep = this.at === 'end' ? { el: this.parts[0].pages.at(-1), o: 1 } : this.at ? { el: this.parts[0].pages[clamp(this.at.p, 0, this.parts[0].pages.length - 1)], o: this.at.o || 0 } : this.spot;
    const first = !!this.at && this.at !== 'end' && !this.at.p && !this.at.o;
    this.at = null;
    this.box.style.setProperty('--sw', Math.min(this.reader.prefs.sw, innerWidth) + 'px');
    this.measure(); this.quiet = Date.now() + 400;
    this.box.scrollTop = first ? keep.el.offsetTop : keep.el.offsetTop + keep.el.offsetHeight * keep.o - this.box.clientHeight / 2;
    this.track();
  }

  track() {
    if (this.dead || !this.flat) return;
    const y = this.box.scrollTop, H = this.box.clientHeight, mid = y + H / 2;
    let lo = 0, hi = this.tops.length - 1;
    while (lo < hi) { const m = (lo + hi + 1) >> 1; if (this.tops[m] <= mid) lo = m; else hi = m - 1; }
    const el = this.flat[lo], b = el.b, n = b.sizes.length / 2, o = clamp((mid - this.tops[lo]) / el.offsetHeight, 0, 1);
    this.spot = { el, o };
    if (b !== this.info) { this.info = b; this.reader.setBook(b); }
    const part = this.parts.find(p => p.info === b), a = part.pages[0].offsetTop, end = part.pages[n - 1].offsetTop + part.pages[n - 1].offsetHeight;
    const done = y + H >= end - 4, f = done ? 1 : clamp((mid - a) / (end - a), .001, .998);
    this.i = el.i;
    this.reader.moved({ p: el.i, o: Math.round(o * 1000) / 1000, f, done }, { value: Math.round(f * 1000), max: 1000, label: `${Math.round(f * 100)}%` });
    if (this.box.scrollHeight - y - H < H * 4) this.more();
  }

  turn(d) { this.box.scrollBy({ top: d * this.box.clientHeight * .85, behavior: 'smooth' }); }
  part() { return this.parts.find(p => p.info === this.info); }
  seek(v) { const p = this.part().pages, a = p[0].offsetTop, z = p.at(-1); this.quiet = Date.now() + 500; this.box.scrollTop = a + (z.offsetTop + z.offsetHeight - a) * v / 1000 - this.box.clientHeight / 2; }
  goPage(i) { this.box.scrollTop = this.part().pages[i].offsetTop; }
  goToc(t) { this.goPage(t.p); }
  tocAt() { let at = -1; this.info.toc.forEach((t, i) => { if (t.p <= this.i) at = i; }); return at; }
  here() { return [this.i]; }
  peek(v) { const p = this.part().pages, a = p[0].offsetTop, z = p.at(-1), y = a + (z.offsetTop + z.offsetHeight - a) * v / 1000; let i = 0; p.forEach((e, k) => { if (e.offsetTop <= y) i = k; }); return { page: null, label: `${Math.round(v / 10)}% · page ${i + 1}` }; }
  place() { return { p: this.i || 0, o: this.spot?.o || 0 }; }
  destroy() { this.dead = true; this.io.disconnect(); cancelAnimationFrame(this.raf); for (const e of this.flat || []) this.drop(e); this.el.remove(); }
}
