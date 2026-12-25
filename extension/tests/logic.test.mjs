import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';

import { computeToday, recordSample } from '../src/sample.js';
import { maskSecret, pruneHistory, pruneOrphans, localDayKey } from '../src/storage.js';
import { adapters } from '../src/adapters.js';
import { fmtMoney, niceStep, hm, round } from '../src/format.js';
import { workdaysFromToday, expectedDaily, visibleExpectedDaily } from '../src/stats.js';
import { computeActionState } from '../src/action-icon.js';

test('manifest: 固定扩展 ID，防止升级后读不到原有本地数据', () => {
  const { key } = JSON.parse(readFileSync(new URL('../manifest.json', import.meta.url), 'utf8'));
  const hash = createHash('sha256').update(Buffer.from(key, 'base64')).digest('hex');
  const id = hash.slice(0, 32).replace(/./g, c => 'abcdefghijklmnop'[parseInt(c, 16)]);
  assert.equal(id, 'djfodnmkljkggjgcmoahjphhpeabpoof');
});

test('computeToday: 首次成功', () => {
  assert.deepEqual(computeToday(null, 5.09, '2026-12-18'), { today: 5.09, reset: false });
});

test('computeToday: 同天递增', () => {
  const prev = { ok: true, used: 5.09, today: 5.09, day: '2026-12-18' };
  assert.deepEqual(computeToday(prev, 6.0, '2026-12-18'), { today: 6.0, reset: false });
});

test('computeToday: 跨天递增', () => {
  const prev = { ok: true, used: 185.4, today: 12.3, day: '2026-12-17' };
  const r = computeToday(prev, 190, '2026-12-18');
  assert.equal(r.today, 4.6);
  assert.equal(r.reset, false);
});

test('computeToday: 跨天回落（换新令牌）从本次读数起算', () => {
  const prev = { ok: true, used: 185.4, today: 20, day: '2026-12-17' };
  const r = computeToday(prev, 2.77, '2026-12-18');
  assert.equal(r.today, 2.77);
  assert.equal(r.reset, false);
});

test('computeToday: 同一天内额度重置 → 累加重置前当天消耗并标记 reset', () => {
  const prev = { ok: true, used: 185.4, today: 12.3, day: '2026-12-18' };
  const r = computeToday(prev, 1.2, '2026-12-18');
  assert.equal(round(r.today, 6), 13.5);
  assert.equal(r.reset, true);
});

test('computeToday: 同一天内多次重置持续累加', () => {
  const prev = { ok: true, used: 1.2, today: 13.5, day: '2026-12-18' };
  const r = computeToday(prev, 0.5, '2026-12-18');
  assert.equal(r.today, 14.0);
  assert.equal(r.reset, true);
});

test('computeToday: 失败记录保留旧成功字段时可继续计算', () => {
  const prev = { ok: false, used: 5.09, today: 5.09, day: '2026-12-18', err: 'boom', at: 1 };
  assert.deepEqual(computeToday(prev, 6.0, '2026-12-18'), { today: 6.0, reset: false });
});

test('recordSample: 成功写入 latest 与 history', () => {
  const store = { latest: {}, history: {} };
  const now = new Date(2026, 11, 18, 11, 30).getTime();
  const rec = recordSample(store, 'k1', { ok: true, used: 5.0, total: 501 }, now);
  assert.equal(rec.ok, true);
  assert.equal(rec.used, 5);
  assert.equal(rec.total, 501);
  assert.equal(rec.remain, 496);
  assert.equal(rec.pct, 99);
  assert.equal(rec.today, 5);
  assert.equal(rec.day, '2026-12-18');
  assert.deepEqual(store.history.k1['2026-12-18'], [{ t: now, today: 5 }]);
});

test('recordSample: 失败时保留上次成功字段，只覆盖 ok/err/at', () => {
  const store = { latest: {}, history: {} };
  const t1 = new Date(2026, 11, 18, 11, 0).getTime();
  recordSample(store, 'k1', { ok: true, used: 5.0, total: 501 }, t1);
  const t2 = t1 + 60000;
  const rec = recordSample(store, 'k1', { ok: false, err: 'HTTP 401 bad' }, t2);
  assert.equal(rec.ok, false);
  assert.equal(rec.err, 'HTTP 401 bad');
  assert.equal(rec.used, 5);
  assert.equal(rec.total, 501);
  assert.equal(rec.today, 5);
  assert.equal(rec.at, t2);
  assert.equal(store.history.k1['2026-12-18'].length, 1);
});

test('recordSample: 首次就失败写入空值', () => {
  const store = { latest: {}, history: {} };
  const now = new Date(2026, 11, 18, 11, 0).getTime();
  const rec = recordSample(store, 'k3', { ok: false, err: 'HTTP 401 x' }, now);
  assert.equal(rec.ok, false);
  assert.equal(rec.used, null);
  assert.equal(rec.total, null);
  assert.equal(rec.today, null);
  assert.equal(rec.day, '2026-12-18');
});

test('recordSample: 额度已用尽按正常状态记录（ok:true + exhausted:true，剩余归零，保留旧值）', () => {
  const store = { latest: {}, history: {} };
  const t1 = new Date(2026, 11, 18, 10, 0).getTime();
  recordSample(store, 'k2', { ok: true, used: 229.6, total: 501 }, t1);
  const t2 = t1 + 60000;
  const rec = recordSample(store, 'k2', { ok: false, exhausted: true, err: 'HTTP 401 额度已用尽' }, t2);
  assert.equal(rec.ok, true);
  assert.equal(rec.exhausted, true);
  assert.equal(rec.remain, 0);
  assert.equal(rec.pct, 0);
  assert.equal(rec.used, 229.6);
  assert.equal(rec.total, 501);
  assert.equal(rec.today, 229.6);
  assert.equal(rec.day, '2026-12-18');
  assert.equal(rec.err, null);
  assert.equal(rec.at, t2);
  // 额度用尽不追加 history 点
  assert.equal(store.history.k2['2026-12-18'].length, 1);

  // 从未成功过的密钥第一次就额度用尽：used/total/today 为 null，仍有 ok:true + exhausted:true
  const store2 = { latest: {}, history: {} };
  const rec2 = recordSample(store2, 'k9', { ok: false, exhausted: true }, t2);
  assert.equal(rec2.ok, true);
  assert.equal(rec2.exhausted, true);
  assert.equal(rec2.used, null);
  assert.equal(rec2.total, null);
  assert.equal(rec2.today, null);
  assert.equal(rec2.remain, 0);
  assert.equal(rec2.pct, 0);
  assert.equal(store2.history.k9, undefined);
});

test('recordSample: 同一天内重置点带 reset 标记且 history 追加', () => {
  const store = { latest: {}, history: {} };
  const t1 = new Date(2026, 11, 18, 9, 0).getTime();
  const t2 = new Date(2026, 11, 18, 10, 0).getTime();
  const t3 = new Date(2026, 11, 18, 11, 0).getTime();
  recordSample(store, 'k1', { ok: true, used: 8.4, total: 501 }, t1);
  recordSample(store, 'k1', { ok: true, used: 8.4, total: 501 }, t2);
  const rec = recordSample(store, 'k1', { ok: true, used: 1.2, total: 501 }, t3);
  assert.equal(rec.today, 9.6);
  const pts = store.history.k1['2026-12-18'];
  assert.equal(pts.length, 3);
  assert.equal(pts[2].reset, true);
  assert.equal(pts[2].today, 9.6);
});

test('appendHistoryPoint: 同 t 覆盖且按 t 升序', () => {
  const store = { latest: {}, history: {} };
  const t1 = 1000;
  const t2 = 2000;
  recordSample(store, 'k1', { ok: true, used: 1, total: 100 }, t2);
  recordSample(store, 'k1', { ok: true, used: 1, total: 100 }, t1);
  const pts = store.history.k1[localDayKey(t1)];
  assert.deepEqual(pts.map((p) => p.t), [t1, t2]);
  // 同 t 覆盖：不会重复追加
  recordSample(store, 'k1', { ok: true, used: 1, total: 100 }, t2);
  assert.equal(pts.length, 2);
});

test('pruneHistory: 保留最近 30 天并清理空 key', () => {
  const history = {
    k1: {
      '2026-11-18': [{ t: 1, today: 1 }],
      '2026-11-19': [{ t: 2, today: 2 }],
      '2026-12-18': [{ t: 3, today: 3 }],
    },
    k2: { '2026-10-01': [{ t: 4, today: 4 }] },
  };
  pruneHistory(history, new Date(2026, 11, 18, 12, 0).getTime(), 30);
  assert.deepEqual(Object.keys(history.k1).sort(), ['2026-11-19', '2026-12-18']);
  assert.equal(history.k2, undefined);
});

test('pruneOrphans: 清理已删除密钥的 latest/history', () => {
  const latest = { k1: {}, k2: {} };
  const history = { k1: {}, k2: {} };
  pruneOrphans(latest, history, [{ id: 'g', keys: [{ id: 'k1' }] }]);
  assert.deepEqual(Object.keys(latest), ['k1']);
  assert.deepEqual(Object.keys(history), ['k1']);
});

test('maskSecret: 掩码规则', () => {
  assert.equal(maskSecret('sk-65kN1234567890V8ve'), 'sk-65k••••••••••V8ve');
  assert.equal(maskSecret('short'), '•••••');
  assert.equal(maskSecret(''), '');
});

test('packy adapter: 成功换算与请求头', async () => {
  let seen = null;
  const fetchImpl = async (url, opts) => {
    seen = { url, opts };
    return {
      ok: true,
      status: 200,
      json: async () => ({
        code: true,
        data: { total_granted: 250500000, total_available: 248000000, name: 'x' },
      }),
    };
  };
  const res = await adapters.packy.fetchUsage({
    baseUrl: 'https://www.packyapi.net/',
    secret: 'sk-test',
    fetchImpl,
  });
  assert.equal(seen.url, 'https://www.packyapi.net/api/usage/token/');
  assert.equal(seen.opts.headers.Authorization, 'Bearer sk-test');
  assert.equal(seen.opts.headers.Accept, 'application/json');
  assert.equal(res.ok, true);
  assert.equal(res.total, 501);
  assert.equal(res.used, 5);
});

test('packy adapter: 401 错误消息取 payload.error.message；额度已用尽标记 exhausted', async () => {
  const fetchImpl = async () => ({
    ok: false,
    status: 401,
    json: async () => ({ error: { code: '', message: '[sk-65kN****V8ve] 该令牌额度已用尽', type: 'packy_api_error' } }),
  });
  const res = await adapters.packy.fetchUsage({ baseUrl: 'https://x.test', secret: 's', fetchImpl });
  assert.equal(res.ok, false);
  assert.equal(res.exhausted, true);
  assert.equal(res.err, 'HTTP 401 [sk-65kN****V8ve] 该令牌额度已用尽');

  // 完整的真实报错后缀（token.UnlimitedQuota ... RemainQuota = -xxx）同样识别为额度用尽
  const fetchFull = async () => ({
    ok: false,
    status: 401,
    json: async () => ({
      error: {
        message:
          '[sk-65kN**********V8ve] 该令牌额度已用尽 !token.UnlimitedQuota && token.RemainQuota = -161754 (request id: 01MA447N59E9WX6X74AG08F11W)',
      },
    }),
  });
  const resFull = await adapters.packy.fetchUsage({ baseUrl: 'https://x.test', secret: 's', fetchImpl: fetchFull });
  assert.equal(resFull.exhausted, true);

  // 其它 401（令牌无效等）仍是普通采样失败
  const fetchOther = async () => ({
    ok: false,
    status: 401,
    json: async () => ({ error: { message: '[sk-xxxx] 无效的令牌' } }),
  });
  const resOther = await adapters.packy.fetchUsage({ baseUrl: 'https://x.test', secret: 's', fetchImpl: fetchOther });
  assert.equal(resOther.ok, false);
  assert.equal(resOther.exhausted, false);
});

test('packy adapter: code !== true / 无响应体 / 超时 / 网络错误', async () => {
  let res = await adapters.packy.fetchUsage({
    baseUrl: 'https://x.test',
    secret: 's',
    fetchImpl: async () => ({ ok: true, status: 200, json: async () => ({ code: false, message: 'bad' }) }),
  });
  assert.equal(res.err, 'HTTP 200 bad');

  res = await adapters.packy.fetchUsage({
    baseUrl: 'https://x.test',
    secret: 's',
    fetchImpl: async () => ({ ok: false, status: 500, json: async () => { throw new Error('no json'); } }),
  });
  assert.equal(res.err, 'HTTP 500');

  res = await adapters.packy.fetchUsage({
    baseUrl: 'https://x.test',
    secret: 's',
    fetchImpl: async () => {
      const e = new Error('timed out');
      e.name = 'TimeoutError';
      throw e;
    },
  });
  assert.equal(res.err, '请求超时（15 秒）');

  res = await adapters.packy.fetchUsage({
    baseUrl: 'https://x.test',
    secret: 's',
    fetchImpl: async () => {
      throw new Error('Failed to fetch');
    },
  });
  assert.equal(res.err, 'Failed to fetch');
});

test('format: fmtMoney / niceStep / hm', () => {
  assert.equal(fmtMoney(501), '501.0');
  assert.equal(fmtMoney(315.6), '315.6');
  assert.equal(fmtMoney(12.3), '12.30');
  assert.equal(fmtMoney(0.567), '0.567');
  assert.equal(niceStep(12.3), 5);
  assert.equal(hm(11.5), '11:30');
  assert.equal(hm(24), '24:00');
});

test('stats: 含今天剩余工作日与今日上限（滚动版）', () => {
  // 2026-12-18 周五：从今天（含）到 12-31 的工作日 = 12-18、21–25、28–31 共 10 天
  assert.equal(workdaysFromToday(new Date(2026, 11, 18)), 10);
  // 周六：不含今天，从下周一 12-21 起到 12-31 共 9 天
  assert.equal(workdaysFromToday(new Date(2026, 11, 19)), 9);
  // 12-31 周四：含今天剩 1 天
  assert.equal(workdaysFromToday(new Date(2026, 11, 31)), 1);
  // 2027-01-02 周六：1 月剩 20 个工作日
  assert.equal(workdaysFromToday(new Date(2027, 0, 2)), 20);

  // 今日上限 =（当前剩余 + 今日已用）÷ 含今天剩余工作日数
  const rec = { ok: true, total: 501, used: 185.4, remain: 315.6, today: 12.3 };
  const exp = expectedDaily(rec, new Date(2026, 11, 18));
  assert.ok(exp);
  assert.equal(exp.workdaysLeft, 10);
  assert.equal(round(exp.daily, 2), 32.79); // (315.6 + 12.3) / 10

  // 同一天内继续消费：remain 变小、today 同比变大 → 今日上限不变
  const later = { ok: true, total: 501, used: 199.8, remain: 301.2, today: 26.7 };
  assert.equal(round(expectedDaily(later, new Date(2026, 11, 18)).daily, 2), 32.79);

  // 跨天：按新一天余额与剩余工作日重算（周六剩 9 天）
  const nextDay = { ok: true, total: 501, used: 200, remain: 301, today: 0 };
  assert.equal(round(expectedDaily(nextDay, new Date(2026, 11, 19)).daily, 2), 33.44);

  assert.equal(expectedDaily({ ok: false }, new Date(2026, 11, 18)), null);
  // 采样失败但保留了上次成功读数（used/total/pct 仍在）→ 仍按旧读数计算
  const failedOld = { ok: false, total: 501, used: 185.4, remain: 315.6, pct: 63, today: 12.3, err: 'HTTP 500' };
  assert.equal(round(expectedDaily(failedOld, new Date(2026, 11, 18)).daily, 2), 32.79);
  assert.equal(expectedDaily({ ok: true, exhausted: true, total: 501, remain: 0, pct: 0 }, new Date(2026, 11, 18)), null);
  // 2026-05-31 周日：从今天起到月底已无工作日 → 不计算
  assert.equal(expectedDaily({ ok: true, total: 501, used: 185.4, remain: 315.6 }, new Date(2026, 4, 31)), null);

  // 当日曲线参考线可见性：ymax 未覆盖今日上限时返回 null（不拉大 Y 轴）；覆盖时才展示
  assert.equal(visibleExpectedDaily(rec, 15, new Date(2026, 11, 18)), null);
  assert.equal(visibleExpectedDaily(rec, 30, new Date(2026, 11, 18)), null);
  const vis = visibleExpectedDaily(rec, 40, new Date(2026, 11, 18));
  assert.ok(vis);
  assert.equal(round(vis.daily, 2), 32.79);
  assert.equal(vis.workdaysLeft, 10);
  assert.equal(visibleExpectedDaily(rec, NaN, new Date(2026, 11, 18)), null);
  assert.equal(visibleExpectedDaily({ ok: true, exhausted: true, total: 501, remain: 0, pct: 0 }, 40, new Date(2026, 11, 18)), null);
});

test('computeActionState: 圆环三档颜色 / 自绘数字 / title（方案 C，不使用 badge）', () => {
  const base = {
    settings: { iconKeyId: 'k1' },
    groups: [{ name: 'Packy 主账号', keys: [{ id: 'k1', name: '令牌 A' }] }],
  };

  let st = computeActionState({
    ...base,
    latest: { k1: { ok: true, used: 185.4, total: 501, remain: 315.6, pct: 63 } },
  });
  assert.equal(st.pct, 63);
  assert.equal(st.iconKind, 'ok');
  assert.equal(st.color, '#34d399');
  assert.equal(st.iconText, '63');
  assert.equal(st.arcPct, 63);
  assert.equal(st.title, 'Genius Battery · Packy 主账号/令牌 A · 剩余 ¥315.6 / ¥501.0（63%）');

  st = computeActionState({ ...base, latest: { k1: { ok: true, used: 330.9, total: 501, remain: 170.1, pct: 34 } } });
  assert.equal(st.color, '#f5a524');
  assert.equal(st.iconText, '34');

  st = computeActionState({ ...base, latest: { k1: { ok: true, used: 460.9, total: 501, remain: 40.1, pct: 8 } } });
  assert.equal(st.color, '#f04d4d');
  assert.equal(st.iconText, '8');

  // 非「图标展示」密钥失败 → 不影响 title / 图标
  const twoKeys = {
    settings: { iconKeyId: 'k1' },
    groups: [{ name: 'Packy 主账号', keys: [{ id: 'k1', name: '令牌 A' }, { id: 'k2', name: '令牌 B' }] }],
  };
  st = computeActionState({
    ...twoKeys,
    latest: {
      k1: { ok: true, used: 185.4, total: 501, remain: 315.6, pct: 63 },
      k2: { ok: false, used: null, total: null, remain: null, pct: null, err: 'HTTP 401' },
    },
  });
  assert.equal(st.iconKind, 'ok');
  assert.equal(st.iconText, '63');
  assert.equal(st.color, '#34d399');
  assert.equal(st.title, 'Genius Battery · Packy 主账号/令牌 A · 剩余 ¥315.6 / ¥501.0（63%）');

  // 「图标展示」密钥失败（此前有成功数据）→ 红环 + '!'，圆弧沿用上次成功 pct，title 追加失败提示
  st = computeActionState({
    ...twoKeys,
    latest: {
      k1: { ok: false, used: 185.4, total: 501, remain: 315.6, pct: 63, err: 'HTTP 401' },
      k2: { ok: true, used: 330.9, total: 501, remain: 170.1, pct: 34 },
    },
  });
  assert.equal(st.iconKind, 'failed');
  assert.equal(st.iconText, '!');
  assert.equal(st.color, '#f04d4d');
  assert.equal(st.arcPct, 63);
  assert.equal(st.pct, 63);
  assert.ok(st.title.includes('⚠ 采样失败'));
  assert.ok(st.title.includes('剩余 ¥315.6 / ¥501.0（63%）'));

  // 「图标展示」密钥失败且无任何成功数据 → 红环 '!'，无数据，title 带分组/密钥名与失败提示
  st = computeActionState({
    ...twoKeys,
    latest: { k1: { ok: false, used: null, total: null, remain: null, pct: null, err: 'HTTP 401' } },
  });
  assert.equal(st.hasData, false);
  assert.equal(st.iconKind, 'failed');
  assert.equal(st.iconText, '!');
  assert.equal(st.arcPct, 0);
  assert.equal(st.color, '#f04d4d');
  assert.equal(st.title, 'Genius Battery · Packy 主账号/令牌 A · ⚠ 采样失败');

  // 「图标展示」密钥额度已用尽（正常状态）→ 红环 0，非失败，title 已用尽
  st = computeActionState({
    ...twoKeys,
    latest: { k1: { ok: true, exhausted: true, used: 229.6, total: 501, remain: 0, pct: 0, today: 229.6 } },
  });
  assert.equal(st.iconKind, 'exhausted');
  assert.equal(st.iconText, '0');
  assert.equal(st.arcPct, 0);
  assert.equal(st.color, '#f04d4d');
  assert.ok(!st.title.includes('采样失败'));
  assert.ok(st.title.includes('Packy 主账号/令牌 A · 已用尽'));
  assert.ok(st.title.includes('剩余 ¥0 / ¥501.0'));

  // 额度已用尽但从未成功过（无 total）→ 仍为 exhausted，title 仅有已用尽
  st = computeActionState({
    ...twoKeys,
    latest: { k1: { ok: true, exhausted: true, used: null, total: null, remain: 0, pct: 0, today: null } },
  });
  assert.equal(st.iconKind, 'exhausted');
  assert.equal(st.iconText, '0');
  assert.equal(st.arcPct, 0);
  assert.equal(st.title, 'Genius Battery · Packy 主账号/令牌 A · 已用尽');

  // 未配置 → 灰色空环，无数字
  st = computeActionState({ settings: { iconKeyId: null }, groups: [], latest: {} });
  assert.equal(st.hasData, false);
  assert.equal(st.iconKind, 'unconfigured');
  assert.equal(st.iconText, '');
  assert.equal(st.color, null);
  assert.equal(st.title, 'Genius Battery');

  // 已配置但无 latest
  st = computeActionState({ ...base, latest: {} });
  assert.equal(st.hasData, false);
  assert.equal(st.iconKind, 'unconfigured');
  assert.equal(st.iconText, '');
  assert.equal(st.title, 'Genius Battery');
});
