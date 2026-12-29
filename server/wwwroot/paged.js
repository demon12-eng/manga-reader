// Page-by-page reading: one page or a two-page spread, right-to-left or left-to-right, with pinch zoom.
import { h, pageUrl, clamp } from './util.js';
import { gestures } from './gesture.js';

const GAP = 20, EASE = 'transform .22s cubic-bezier(.22,.8,.24,1)';

export class Paged {
  constructor(reader, info, start) {
    Object.assign(this, { reader, info });
    this.n = info.sizes.length / 2;
    this.page = start === 'end' ? this.n - 1 : clamp(start.p, 0, this.n - 1);
    this.sign = info.dir === 'rtl' ? -1 : 1;
    this.track = h('div', { class: 'track' });
    this.el = h('div', { class: 'stage' }, this.track);
    this.spreads = []; this.live = new Map(); this.fetched = new Set(); this.queue = 0;
    this.z = { s: 1, x: 0, y: 0 };
    gestures(this.el, {
      tap: (x, y, e) => this.tap(x, y, e),
      begin: () => { this.from = this.current(); this.zf = { ...this.z }; this.track.style.transition = 'none'; },
      drag: (dx, dy) => { if (this.z.s > 1) { this.zoomTo(this.z.s, this.zf.x + dx, this.zf.y + dy); return; } const edge = (dx * this.sign > 0 && this.k === 0); this.shift(this.from + (edge ? dx * .25 : dx)); },
      end: (dx, dy, v) => {
        if (this.z.s > 1) return;
        const go = Math.abs(dx) > this.W * .18 || Math.abs(v) > .35 && Math.abs(dx) > 20;
        if (go) this.turn(-Math.sign(dx) * this.sign, true); else this.settle(true);
      },
      pinchStart: m => { this.zp = { ...this.z, m }; this.settle(false); },
      pinch: (f, m) => { const s = clamp(this.zp.s * f, .7, 5), k = s / this.zp.s; this.zoomTo(s, m.x - (this.zp.m.x - this.zp.x) * k, m.y - (this.zp.m.y - this.zp.y) * k, true); },
      pinchEnd: () => { if (this.z.s < 1.05) this.unzoom(true); else { this.zoomTo(this.z.s, this.z.x, this.z.y); this.sharpen(); } },
    });
    this.el.addEventListener('wheel', e => { e.preventDefault(); const now = Date.now(); if (now - (this.wt || 0) < 180 || Math.abs(e.deltaY) + Math.abs(e.deltaX) < 8) return; this.wt = now; this.turn(Math.sign(Math.abs(e.deltaY) > Math.abs(e.deltaX) ? e.deltaY : e.deltaX * this.sign), false); }, { passive: false });
  }

  ratio(i) { return this.info.sizes[i * 2] / this.info.sizes[i * 2 + 1]; }

  relayout() {
    this.W = this.el.clientWidth || innerWidth; this.H = this.el.clientHeight || innerHeight;
    const { layout = 'auto', shift } = this.info.prefs;
    const two = layout === 'double' || layout === 'auto' && this.W > this.H * 1.05;
    this.spreads = [];
    for (let i = 0; i < this.n;) {
      const pair = two && (i > 0 || shift) && i + 1 < this.n && this.ratio(i) < 1.05 && this.ratio(i + 1) < 1.05;
      this.spreads.push(pair ? [i, i + 1] : [i]); i += pair ? 2 : 1;
    }
    this.k = this.atEnd ? this.spreads.length : Math.max(0, this.spreads.findIndex(s => s.includes(this.page)));
    this.track.replaceChildren(); this.live.clear(); this.z = { s: 1, x: 0, y: 0 };
    this.settle(false); this.fill(); this.report();
  }

  build(k) {
    const el = h('div', { class: 'spread', style: `left:${k * this.sign * (this.W + GAP)}px` });
    if (k === this.spreads.length) { el.append(this.reader.endCard()); return { el, boxes: [] }; }
    const pages = this.spreads[k], sum = pages.reduce((a, i) => a + this.ratio(i), 0), hgt = Math.min(this.H, this.W / sum);
    const boxes = pages.map(i => {
      const box = h('div', { class: 'pg', style: `width:${hgt * this.ratio(i)}px;height:${hgt}px` });
      box.i = i; this.load(box); return box;
    });
    el.append(h('div', { class: 'zoom' }, boxes));
    return { el, boxes, w: hgt * sum, h: hgt };
  }

  load(box, tries = 0) {
    const img = new Image(); img.draggable = false; img.alt = `Page ${box.i + 1}`;
    const ready = () => { box.replaceChildren(img); box.classList.add('ok'); };
    img.onload = ready;
    img.onerror = () => {
      if (this.dead) return;
      if (tries > 1) box.replaceChildren(h('div', { class: 'msg' }, 'This page didn’t load. Trying again…'));
      setTimeout(() => { if (box.isConnected) this.load(box, tries + 1); }, Math.min(8000, 700 * 2 ** tries));
    };
    img.src = pageUrl(this.info, box.i);
    if (img.complete && img.naturalWidth) ready();
    else img.decode?.().catch(() => {});
  }

  /** Keeps nearby spreads built and decoded, and fetches further ahead than anyone can tap. */
  fill() {
    const lo = Math.max(0, this.k - 2), hi = Math.min(this.spreads.length, this.k + 4);
    for (const [k, s] of this.live) if (k < lo || k > hi) { s.el.remove(); this.live.delete(k); }
    const order = [this.k]; for (let d = 1; d < 5; d++) order.push(this.k + d, this.k - d);
    for (const k of order) if (k >= lo && k <= hi && !this.live.has(k)) { const s = this.build(k); this.live.set(k, s); this.track.append(s.el); }
    this.ahead();
  }
  ahead() {
    const first = this.spreads[Math.min(this.k + 4, this.spreads.length - 1)][0];
    for (let i = first; i < Math.min(this.n, first + 14) && this.queue < 3; i++) {
      if (this.fetched.has(i)) continue;
      this.fetched.add(i); this.queue++;
      fetch(pageUrl(this.info, i), { priority: 'low' }).then(r => r.blob()).catch(() => this.fetched.delete(i)).finally(() => { this.queue--; if (!this.dead) setTimeout(() => this.ahead(), this.queue ? 0 : 30); });
    }
  }

  current() { const t = getComputedStyle(this.track).transform; return t === 'none' ? 0 : new DOMMatrix(t).m41; }
  shift(x) { this.track.style.transform = `translate3d(${x}px,0,0)`; }
  settle(anim) { this.track.style.transition = anim ? EASE : 'none'; this.shift(-this.k * this.sign * (this.W + GAP)); }

  turn(d, anim = this.reader.prefs.slideTaps) {
    this.unzoom(false);
    const k = this.k + d;
    if (k < 0) { this.settle(true); this.reader.chapter(-1, 'end'); return; }
    if (k > this.spreads.length) { if (this.info.next) this.reader.chapter(1); else this.settle(true); return; }
    this.go(k, anim);
  }
  go(k, anim) {
    this.k = k; this.atEnd = k === this.spreads.length;
    if (!this.atEnd) this.page = this.spreads[k][0];
    this.settle(anim); this.fill(); this.report();
  }
  report() {
    const s = this.spreads[Math.min(this.k, this.spreads.length - 1)], lastPage = s[s.length - 1] + 1, f = lastPage / this.n;
    this.reader.moved({ p: this.page, o: 0, f, done: f >= 1 }, { value: this.page, max: this.n - 1, label: `${s.length > 1 ? `${s[0] + 1}–${lastPage}` : lastPage} / ${this.n}`, sub: this.info.toc[this.tocAt()]?.t });
  }

  tap(x, y) {
    if (this.atEnd) { if (x * this.sign > (this.sign > 0 ? this.W * .7 : -this.W * .3)) this.turn(1); else if (x * this.sign < (this.sign > 0 ? this.W * .3 : -this.W * .7)) this.turn(-1); return; }
    const side = x < this.W * .32 ? -1 : x > this.W * .68 ? 1 : 0;
    if (side) { this.reader.ui(false); this.turn(side * this.sign); return; }
    // Only the middle waits for a second tap, so page turns are never held up.
    if (this.tt) { clearTimeout(this.tt); this.tt = 0; if (this.z.s > 1) this.unzoom(true); else { this.zoomTo(2.2, x - x * 2.2, y - y * 2.2, false, true); this.sharpen(); } }
    else this.tt = setTimeout(() => { this.tt = 0; this.reader.ui(); }, 230);
  }

  zoomTo(s, x, y, loose, anim) {
    const sp = this.live.get(this.k); if (!sp?.w) return;
    if (!loose) {
      const fit = (v, view, size) => { const o = (view - size) / 2; return size * s <= view ? (view - size * s) / 2 - o * s : clamp(v + o * s, view - size * s, 0) - o * s; };
      x = fit(x, this.W, sp.w); y = fit(y, this.H, sp.h);
    }
    this.z = { s, x, y };
    const el = sp.el.firstChild; el.style.transition = anim ? EASE : 'none'; el.style.transform = s === 1 ? '' : `translate3d(${x}px,${y}px,0) scale(${s})`;
  }
  unzoom(anim) { if (this.z.s !== 1 || this.z.x) this.zoomTo(1, 0, 0, false, anim); this.z = { s: 1, x: 0, y: 0 }; }
  sharpen() {
    for (const box of this.live.get(this.k)?.boxes || []) {
      if (box.full) continue; box.full = true;
      const img = new Image(); img.src = pageUrl(this.info, box.i, 0);
      img.decode().then(() => { box.replaceChildren(img); box.classList.add('ok'); }).catch(() => { box.full = false; });
    }
  }

  seek(v) { this.goPage(v); }
  goPage(i) { this.unzoom(false); this.go(this.spreads.findIndex(s => s.includes(clamp(i, 0, this.n - 1))), false); }
  goToc(t) { this.goPage(t.p); }
  tocAt() { let at = -1; this.info.toc.forEach((t, i) => { if (t.p <= this.page + (this.spreads[this.k]?.length || 1) - 1) at = i; }); return at; }
  here() { return this.spreads[this.k] || []; }
  peek(v) { return { page: v, label: `${v + 1}` }; }
  place() { return { p: this.page, o: 0 }; }
  destroy() { this.dead = true; clearTimeout(this.tt); this.el.remove(); }
}
