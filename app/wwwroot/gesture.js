// One finger drags or taps, two fingers pinch. Shared by the page and novel readers.
export function gestures(el, on) {
  const pts = new Map(); let start = null, mode = null, last = null, pinch = null;
  const pos = e => ({ x: e.clientX, y: e.clientY });
  const down = e => {
    if (e.button > 0 || e.target.closest?.('button')) return;
    pts.set(e.pointerId, pos(e));
    if (pts.size === 1) { start = { ...pos(e), t: e.timeStamp, id: e.pointerId, e }; mode = null; last = [{ ...pos(e), t: e.timeStamp }]; }
    if (pts.size === 2 && on.pinch) {
      if (mode === 'drag') on.end?.(0, 0, 0);
      const [a, b] = [...pts.values()]; mode = 'pinch'; pinch = { d: Math.hypot(a.x - b.x, a.y - b.y) || 1 };
      on.pinchStart({ x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 });
    }
  };
  const move = e => {
    if (!pts.has(e.pointerId)) return;
    pts.set(e.pointerId, pos(e));
    if (mode === 'pinch' && pts.size >= 2) { const [a, b] = [...pts.values()]; on.pinch(Math.hypot(a.x - b.x, a.y - b.y) / pinch.d, { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 }); return; }
    if (!start || e.pointerId !== start.id || mode === 'pinch') return;
    const dx = e.clientX - start.x, dy = e.clientY - start.y;
    if (!mode && Math.hypot(dx, dy) > 9) {
      if (el.selecting?.()) { mode = 'none'; return; }
      mode = 'drag'; try { el.setPointerCapture(e.pointerId); } catch { /* pointer already gone */ }
      on.begin?.(dx, dy);
    }
    if (mode === 'drag') { last.push({ ...pos(e), t: e.timeStamp }); if (last.length > 6) last.shift(); on.drag?.(dx, dy); }
  };
  const up = e => {
    if (!pts.delete(e.pointerId)) return;
    if (mode === 'pinch') { if (pts.size === 0) { mode = null; start = null; } else if (pts.size === 1) on.pinchEnd?.(); return; }
    if (!start || e.pointerId !== start.id) return;
    const dx = e.clientX - start.x, dy = e.clientY - start.y, cancelled = e.type === 'pointercancel';
    if (mode === 'drag') { const a = last[0], dt = Math.max(1, e.timeStamp - a.t); on.end?.(cancelled ? 0 : dx, cancelled ? 0 : dy, cancelled ? 0 : (e.clientX - a.x) / dt); }
    else if (!mode && !cancelled && e.timeStamp - start.t < 450) on.tap?.(e.clientX, e.clientY, e);
    start = null; mode = null;
  };
  el.addEventListener('pointerdown', down); el.addEventListener('pointermove', move); el.addEventListener('pointerup', up); el.addEventListener('pointercancel', up);
}
