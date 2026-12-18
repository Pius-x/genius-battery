// chrome.storage.local 读写与纯工具

export const INTERVALS = [5, 10, 20, 30, 60, 120];
export const DEFAULT_SETTINGS = { intervalMin: 10, iconKeyId: null };
export const HISTORY_DAYS = 30;

export function localDayKey(ts = Date.now()) {
  const d = new Date(ts);
  return d.getFullYear() + '-' + String(d.getMonth() + 1).padStart(2, '0') + '-' + String(d.getDate()).padStart(2, '0');
}

export function makeId() {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  return Date.now().toString(36) + '-' + Math.random().toString(36).slice(2, 10);
}

// 保留前 6 位 + 10 个圆点 + 后 4 位；长度不足 10 时全部圆点
export function maskSecret(secret) {
  const s = String(secret == null ? '' : secret);
  if (!s) return '';
  if (s.length < 10) return '•'.repeat(s.length);
  return s.slice(0, 6) + '••••••••••' + s.slice(-4);
}

// 裁剪 history 中早于「今天 - (keepDays - 1)」的日期；删空的 key
export function pruneHistory(history, now = Date.now(), keepDays = HISTORY_DAYS) {
  const cutoff = new Date(now);
  cutoff.setHours(0, 0, 0, 0);
  cutoff.setDate(cutoff.getDate() - (keepDays - 1));
  const cutoffKey = localDayKey(cutoff.getTime());
  for (const keyId of Object.keys(history)) {
    const days = history[keyId] || {};
    for (const day of Object.keys(days)) {
      if (day < cutoffKey) delete days[day];
    }
    if (!Object.keys(days).length) delete history[keyId];
  }
  return history;
}

// 清理已删除密钥对应的 latest / history
export function pruneOrphans(latest, history, groups) {
  const live = new Set();
  for (const g of groups || []) {
    for (const k of g.keys || []) live.add(k.id);
  }
  for (const id of Object.keys(latest || {})) {
    if (!live.has(id)) delete latest[id];
  }
  for (const id of Object.keys(history || {})) {
    if (!live.has(id)) delete history[id];
  }
}

export function normalizeState(raw = {}) {
  const settings = { ...DEFAULT_SETTINGS, ...(raw.settings || {}) };
  if (!INTERVALS.includes(Number(settings.intervalMin))) settings.intervalMin = DEFAULT_SETTINGS.intervalMin;
  settings.intervalMin = Number(settings.intervalMin);
  return {
    settings,
    groups: Array.isArray(raw.groups) ? raw.groups : [],
    latest: raw.latest && typeof raw.latest === 'object' ? raw.latest : {},
    history: raw.history && typeof raw.history === 'object' ? raw.history : {},
    lastSampleAt: Number(raw.lastSampleAt) || 0,
  };
}

export async function loadState() {
  const raw = await chrome.storage.local.get(['settings', 'groups', 'latest', 'history', 'lastSampleAt']);
  return normalizeState(raw);
}

export async function saveState(patch) {
  await chrome.storage.local.set(patch);
}
