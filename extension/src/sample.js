// 今日消耗（today）、额度重置算法与采样记录（纯函数，可 Node 单测）

import { localDayKey } from './storage.js';
import { round } from './format.js';

/**
 * 计算本次成功采样的「今日累计消耗」。
 * @param {object|null} prev 上一次 latest[keyId]（可为失败记录，保留旧成功字段）
 * @param {number} used 本次本周期累计已用（元）
 * @param {string} day 当天本地日期 YYYY-MM-DD
 * @returns {{ today: number, reset: boolean }}
 */
export function computeToday(prev, used, day) {
  const hasPrev =
    prev &&
    typeof prev.used === 'number' &&
    Number.isFinite(prev.used) &&
    typeof prev.day === 'string';
  if (!hasPrev) return { today: round(used, 6), reset: false };

  const prevUsed = prev.used;
  const prevToday = typeof prev.today === 'number' && Number.isFinite(prev.today) ? prev.today : 0;

  // 读数回落 = 额度重置 / 换新周期
  if (used < prevUsed - 1e-9) {
    if (prev.day === day) {
      // 同一天内重置：保留重置前今天已用的部分，当日累计不回落，并标记 reset
      return { today: round(Math.max(0, prevToday) + used, 6), reset: true };
    }
    // 跨天后回落：新的一天从本次读数起算
    return { today: round(used, 6), reset: false };
  }

  if (prev.day === day) {
    return { today: round(prevToday + (used - prevUsed), 6), reset: false };
  }
  // 跨天且未回落
  return { today: round(Math.max(0, used - prevUsed), 6), reset: false };
}

export function appendHistoryPoint(history, keyId, day, point) {
  const byDay = history[keyId] || (history[keyId] = {});
  const arr = byDay[day] || (byDay[day] = []);
  const idx = arr.findIndex((p) => p.t === point.t);
  if (idx >= 0) arr[idx] = point;
  else arr.push(point);
  arr.sort((a, b) => a.t - b.t);
  return arr;
}

/**
 * 把一次采样结果写入 store.latest / store.history（原地修改并返回最新记录）。
 * @param {{ latest: object, history: object }} store
 * @param {string} keyId
 * @param {{ ok: boolean, exhausted?: boolean, used?: number, total?: number, err?: string }} res
 * @param {number} now
 */
export function recordSample(store, keyId, res, now = Date.now()) {
  const latest = store.latest || (store.latest = {});
  const history = store.history || (store.history = {});
  const day = localDayKey(now);
  const prev = latest[keyId] || null;

  if (!res || res.ok !== true) {
    // 额度用尽：正常业务状态（不是采样失败）—— 记为 ok:true + exhausted:true，剩余归零，
    // 沿用上一次成功读数的 used/total/today/day，便于曲线与统计继续展示；不追加 history 点
    if (res && res.exhausted === true) {
      const base = prev || {};
      const num = (v) => (typeof v === 'number' && Number.isFinite(v) ? v : null);
      latest[keyId] = {
        ok: true,
        exhausted: true,
        used: num(base.used),
        total: num(base.total),
        remain: 0,
        pct: 0,
        today: num(base.today),
        day: typeof base.day === 'string' ? base.day : day,
        at: now,
        err: null,
      };
      return latest[keyId];
    }

    const err = (res && res.err) || '采样失败';
    if (prev) {
      // 失败态保留上一次成功的 used/total/remain/pct/today，仅覆盖 ok / err / at
      latest[keyId] = { ...prev, ok: false, err, at: now };
    } else {
      latest[keyId] = {
        ok: false,
        used: null,
        total: null,
        remain: null,
        pct: null,
        today: null,
        day,
        at: now,
        err,
      };
    }
    return latest[keyId];
  }

  const used = round(Number(res.used) || 0, 6);
  const total = round(Number(res.total) || 0, 6);
  const { today, reset } = computeToday(prev, used, day);
  const remain = round(Math.max(0, total - used), 6);
  const pct = total > 0 ? Math.max(0, Math.min(100, Math.round((remain / total) * 100))) : 0;

  const rec = {
    ok: true,
    used,
    total,
    remain,
    pct,
    today: round(Math.max(0, today), 6),
    day,
    at: now,
    err: null,
  };
  latest[keyId] = rec;

  const point = { t: now, today: rec.today };
  if (reset) point.reset = true;
  appendHistoryPoint(history, keyId, day, point);
  return rec;
}
