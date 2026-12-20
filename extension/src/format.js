// 纯格式化工具（background / popup 共用，不依赖 chrome）

export function round(n, digits = 6) {
  if (typeof n !== 'number' || !Number.isFinite(n)) return n;
  const p = Math.pow(10, digits);
  return Math.round((n + Number.EPSILON) * p) / p;
}

export function fmtMoney(n) {
  if (typeof n !== 'number' || !Number.isFinite(n)) return '—';
  return n >= 100 ? n.toFixed(1) : n >= 1 ? n.toFixed(2) : n.toFixed(3);
}

export function hm(h) {
  let hh = Math.floor(h);
  let mm = Math.round((h - hh) * 60);
  if (mm === 60) {
    hh += 1;
    mm = 0;
  }
  return String(hh).padStart(2, '0') + ':' + String(mm).padStart(2, '0');
}

export function hmFromTs(ts) {
  const d = new Date(ts);
  return String(d.getHours()).padStart(2, '0') + ':' + String(d.getMinutes()).padStart(2, '0');
}

export function niceStep(maxV) {
  const raw = (maxV || 1) / 4;
  const p = Math.pow(10, Math.floor(Math.log10(raw || 1)));
  const n = raw / p;
  const step = n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10;
  return step * p;
}

export function fmtTick(v) {
  return (Math.round(v * 100) / 100).toString();
}

export function pad2(n) {
  return String(n).padStart(2, '0');
}
