import test from 'node:test';
import assert from 'node:assert/strict';
import { localDayKey as localDay } from '../src/storage.js';

// ---- chrome / OffscreenCanvas / fetch 最小 mock ----
const listeners = { installed: [], startup: [], alarm: [], message: [] };
const storage = {};
const alarms = new Map();
const actionCalls = [];
let fetchCalls = 0;
let fetchImpl = async () => {
  throw new Error('fetchImpl not set');
};

globalThis.chrome = {
  storage: {
    local: {
      async get(keys) {
        const out = {};
        for (const k of keys) {
          if (k in storage) out[k] = structuredClone(storage[k]);
        }
        return out;
      },
      async set(obj) {
        for (const [k, v] of Object.entries(obj)) storage[k] = structuredClone(v);
      },
    },
  },
  alarms: {
    async get(name) {
      return alarms.get(name) || null;
    },
    async create(name, info) {
      alarms.set(name, { name, ...info });
    },
    onAlarm: { addListener: (fn) => listeners.alarm.push(fn) },
  },
  runtime: {
    onInstalled: { addListener: (fn) => listeners.installed.push(fn) },
    onStartup: { addListener: (fn) => listeners.startup.push(fn) },
    onMessage: { addListener: (fn) => listeners.message.push(fn) },
  },
  action: {
    async setIcon(p) {
      actionCalls.push(['setIcon', p]);
    },
    async setTitle(p) {
      actionCalls.push(['setTitle', p]);
    },
    async setBadgeText(p) {
      actionCalls.push(['setBadgeText', p]);
    },
    async setBadgeBackgroundColor(p) {
      actionCalls.push(['setBadgeBackgroundColor', p]);
    },
    async setBadgeTextColor(p) {
      actionCalls.push(['setBadgeTextColor', p]);
    },
  },
};

globalThis.OffscreenCanvas = class {
  constructor(w, h) {
    this.width = w;
    this.height = h;
  }
  getContext() {
    return {
      clearRect() {},
      save() {},
      translate() {},
      scale() {},
      beginPath() {},
      closePath() {},
      moveTo() {},
      lineTo() {},
      arcTo() {},
      arc() {},
      roundRect() {},
      stroke() {},
      fill() {},
      fillText() {},
      restore() {},
      getImageData(x, y, w, h) {
        return { width: w, height: h, data: new Uint8ClampedArray(w * h * 4) };
      },
    };
  }
};

globalThis.fetch = (...args) => {
  fetchCalls++;
  return fetchImpl(...args);
};

await import('../background.js');

const TOKEN = 500000;
function okJson(granted, usedYuan) {
  return {
    ok: true,
    status: 200,
    json: async () => ({
      code: true,
      data: {
        total_granted: granted * TOKEN,
        total_available: granted * TOKEN - Math.round(usedYuan * TOKEN),
      },
    }),
  };
}

function lastAction(kind) {
  const hits = actionCalls.filter((c) => c[0] === kind);
  return hits.length ? hits[hits.length - 1][1] : null;
}

function sendMessage(msg) {
  return new Promise((resolve) => {
    let responded = false;
    const ret = listeners.message[0](msg, {}, (resp) => {
      responded = true;
      resolve(resp);
    });
    assert.equal(ret, true, 'message listener 应返回 true 表示异步响应');
    assert.equal(responded, false);
  });
}

test.beforeEach(async () => {
  // 让 background.js 顶层 refreshActionFromStorage() 的异步初始化先跑完
  await new Promise((r) => setTimeout(r, 5));
  actionCalls.length = 0;
  fetchCalls = 0;
});

test('onInstalled: 初始化默认 settings、alarm、立即采样并更新图标', async () => {
  storage.settings = { intervalMin: 10, iconKeyId: 'k1' };
  storage.groups = [
    {
      id: 'g1',
      name: 'Packy 主账号',
      baseUrl: 'https://www.packyapi.net',
      adapter: 'packy',
      keys: [
        { id: 'k1', name: '令牌 A', secret: 'sk-aaa' },
        { id: 'k2', name: '令牌 B', secret: 'sk-bbb' },
      ],
    },
  ];
  fetchImpl = async (url, opts) => {
    if (opts.headers.Authorization === 'Bearer sk-aaa') return okJson(501, 185.4);
    return okJson(501, 330.9);
  };

  await listeners.installed[0]();

  assert.equal(alarms.get('sample').periodInMinutes, 10);
  assert.equal(storage.latest.k1.ok, true);
  assert.equal(storage.latest.k1.used, 185.4);
  assert.equal(storage.latest.k1.total, 501);
  assert.equal(storage.latest.k1.remain, 315.6);
  assert.equal(storage.latest.k1.pct, 63);
  assert.equal(storage.latest.k1.today, 185.4);
  assert.equal(storage.history.k1[storage.latest.k1.day].length, 1);
  assert.ok(storage.lastSampleAt > 0);

  // 方案 C：不使用 Chrome badge，始终清空
  assert.deepEqual(lastAction('setBadgeText'), { text: '' });
  assert.equal(lastAction('setBadgeBackgroundColor'), null, '不应再设置 badge 背景色');
  assert.ok(lastAction('setTitle').title.includes('Packy 主账号/令牌 A'));
  assert.ok(lastAction('setTitle').title.includes('剩余 ¥315.6 / ¥501.0（63%）'));
  assert.ok(lastAction('setIcon').imageData[16]);
  assert.ok(lastAction('setIcon').imageData[32]);
  assert.ok(lastAction('setIcon').imageData[48]);
});

test('refresh: 同一密钥增量累加；非图标密钥 401 失败保留旧值但不影响工具栏图标', async () => {
  fetchImpl = async (url, opts) => {
    if (opts.headers.Authorization === 'Bearer sk-aaa') return okJson(501, 190);
    return {
      ok: false,
      status: 401,
      json: async () => ({ error: { message: '[sk-bbb] 无效的令牌' } }),
    };
  };

  const resp = await sendMessage({ type: 'refresh' });
  assert.equal(resp.ok, true);

  assert.equal(storage.latest.k1.used, 190);
  assert.equal(storage.latest.k1.today, 190);
  assert.equal(storage.history.k1[storage.latest.k1.day].length, 2);

  assert.equal(storage.latest.k2.ok, false);
  assert.equal(storage.latest.k2.err, 'HTTP 401 [sk-bbb] 无效的令牌');
  assert.equal(storage.latest.k2.used, 330.9, '失败时保留上次成功字段');
  assert.equal(storage.latest.k2.today, 330.9);

  // k1 是当前图标密钥且成功 → k2 失败不影响工具栏图标（无 badge，无失败提示）
  assert.deepEqual(lastAction('setBadgeText'), { text: '' });
  assert.ok(!lastAction('setTitle').title.includes('采样失败'));

  // 把当前图标密钥切到失败的 k2 → 图标绘制红环 '!'（title 追加失败提示，沿用 k2 上次成功数据）
  storage.settings.iconKeyId = 'k2';
  await sendMessage({ type: 'settingsUpdated' });
  assert.deepEqual(lastAction('setBadgeText'), { text: '' });
  assert.ok(lastAction('setTitle').title.includes('Packy 主账号/令牌 B'));
  assert.ok(lastAction('setTitle').title.includes('剩余 ¥170.1 / ¥501.0（34%）'));
  assert.ok(lastAction('setTitle').title.includes('⚠ 采样失败'));
});

test('refresh: 额度已用尽按正常状态处理（ok:true + exhausted，不是采样失败）', async () => {
  const snapshot = JSON.parse(JSON.stringify({
    settings: storage.settings, groups: storage.groups, latest: storage.latest,
    history: storage.history, lastSampleAt: storage.lastSampleAt,
  }));
  storage.settings = { intervalMin: 10, iconKeyId: 'k1' };
  storage.groups = [
    { id: 'g1', name: 'Packy 主账号', baseUrl: 'https://www.packyapi.net', adapter: 'packy',
      keys: [{ id: 'k1', name: '令牌 A', secret: 'sk-aaa' }, { id: 'k2', name: '令牌 B', secret: 'sk-bbb' }] },
  ];
  storage.latest = {
    k1: { ok: true, used: 185.4, total: 501, remain: 315.6, pct: 63, today: 1, day: localDay(), at: 1, err: null },
    k2: { ok: true, used: 330.9, total: 501, remain: 170.1, pct: 34, today: 3.2, day: localDay(), at: 1, err: null },
  };
  storage.history = { k1: {}, k2: {} };
  fetchImpl = async (url, opts) => {
    if (opts.headers.Authorization === 'Bearer sk-aaa') return okJson(501, 191);
    return {
      ok: false,
      status: 401,
      json: async () => ({
        error: {
          message:
            '[sk-bbb] 该令牌额度已用尽 !token.UnlimitedQuota && token.RemainQuota = -161754 (request id: 01MA447N59E9WX6X74AG08F11W)',
        },
      }),
    };
  };

  const resp = await sendMessage({ type: 'refresh' });
  assert.equal(resp.ok, true);

  const k2 = storage.latest.k2;
  assert.equal(k2.ok, true, '额度用尽不是采样失败');
  assert.equal(k2.exhausted, true);
  assert.equal(k2.remain, 0);
  assert.equal(k2.pct, 0);
  assert.equal(k2.used, 330.9);
  assert.equal(k2.total, 501);
  assert.equal(k2.today, 3.2);
  assert.equal(k2.err, null);

  // 当前图标密钥 k1 正常 → 不受 k2 影响
  assert.ok(!lastAction('setTitle').title.includes('采样失败'));
  assert.ok(lastAction('setTitle').title.includes('剩余 ¥310.0 / ¥501.0（62%）'));

  // 切到已用尽的 k2 → 图标文字 0，title 显示已用尽（不是 采样失败）
  storage.settings.iconKeyId = 'k2';
  await sendMessage({ type: 'settingsUpdated' });
  assert.deepEqual(lastAction('setBadgeText'), { text: '' });
  const title = lastAction('setTitle').title;
  assert.ok(title.includes('Packy 主账号/令牌 B'));
  assert.ok(title.includes('已用尽'));
  assert.ok(!title.includes('采样失败'));

  // 恢复共享状态，避免影响后续用例
  Object.assign(storage, snapshot);
});

test('refresh: 同一天内额度重置 → today 累加并打 reset 标记', async () => {
  await new Promise((r) => setTimeout(r, 5)); // 跨过毫秒，避免同一 t 覆盖
  storage.settings.iconKeyId = 'k1';
  fetchImpl = async (url, opts) => {
    if (opts.headers.Authorization === 'Bearer sk-aaa') return okJson(501, 2.77);
    return okJson(501, 330.9);
  };
  const beforeLen = (storage.history.k1[storage.latest.k1.day] || []).length;

  const resp = await sendMessage({ type: 'refresh' });
  assert.equal(resp.ok, true);

  assert.equal(storage.latest.k1.used, 2.77);
  assert.equal(storage.latest.k1.today, 192.77);
  const pts = storage.history.k1[storage.latest.k1.day];
  assert.equal(pts.length, beforeLen + 1);
  const last = pts[pts.length - 1];
  assert.equal(last.reset, true);
  assert.equal(last.today, 192.77);
  assert.deepEqual(lastAction('setBadgeText'), { text: '' });
});

test('settingsUpdated: 采样周期变化时重建 alarm', async () => {
  storage.settings.intervalMin = 5;
  fetchImpl = async (url, opts) => {
    if (opts.headers.Authorization === 'Bearer sk-aaa') return okJson(501, 3);
    return okJson(501, 331);
  };
  const resp = await sendMessage({ type: 'settingsUpdated' });
  assert.equal(resp.ok, true);
  assert.equal(alarms.get('sample').periodInMinutes, 5);
});

test('iconKeyUpdated: 切换图标展示密钥只重绘图标，不触发采样', async () => {
  storage.settings = { intervalMin: 10, iconKeyId: 'k2' };
  storage.groups = [
    { id: 'g1', name: 'Packy 主账号', baseUrl: 'https://www.packyapi.net', adapter: 'packy',
      keys: [{ id: 'k1', name: '令牌 A', secret: 'sk-aaa' }, { id: 'k2', name: '令牌 B', secret: 'sk-bbb' }] },
  ];
  storage.latest = {
    k1: { ok: true, used: 185.4, total: 501, remain: 315.6, pct: 63, today: 1, day: localDay(), at: 1, err: null },
    k2: { ok: true, used: 330.9, total: 501, remain: 170.1, pct: 34, today: 1, day: localDay(), at: 1, err: null },
  };
  fetchCalls = 0;
  const callsBefore = actionCalls.length;
  const resp = await sendMessage({ type: 'iconKeyUpdated' });
  assert.equal(resp.ok, true);
  assert.equal(fetchCalls, 0, '不应触发采样请求');
  assert.ok(actionCalls.length > callsBefore, '应重绘图标');
  assert.deepEqual(lastAction('setBadgeText'), { text: '' });
  assert.ok(lastAction('setTitle').title.includes('Packy 主账号/令牌 B'));
});

test('onStartup: 距上次采样未超周期不补采；超周期立即补采', async () => {
  storage.settings.intervalMin = 10;
  fetchImpl = async (url, opts) => {
    if (opts.headers.Authorization === 'Bearer sk-aaa') return okJson(501, 4);
    return okJson(501, 332);
  };

  storage.lastSampleAt = Date.now();
  await listeners.startup[0]();
  assert.equal(fetchCalls, 0, '刚采过不应补采');

  storage.lastSampleAt = Date.now() - 11 * 60000;
  await listeners.startup[0]();
  assert.equal(fetchCalls, 2, '超过周期应采 2 个密钥');
  assert.ok(storage.lastSampleAt > Date.now() - 5000);
});

test('alarm 触发采样；并发 refresh 共用同一次采样（防重）', async () => {
  let release;
  const gate = new Promise((resolve) => {
    release = resolve;
  });
  fetchImpl = async (url, opts) => {
    await gate;
    if (opts.headers.Authorization === 'Bearer sk-aaa') return okJson(501, 5);
    return okJson(501, 333);
  };

  const p1 = sendMessage({ type: 'refresh' });
  const p2 = sendMessage({ type: 'refresh' });
  await new Promise((r) => setTimeout(r, 10));
  release();
  const [r1, r2] = await Promise.all([p1, p2]);
  assert.equal(r1.ok, true);
  assert.equal(r2.ok, true);
  assert.equal(fetchCalls, 2, '两个并发 refresh 只应触发一轮采样（2 个密钥）');

  fetchCalls = 0;
  fetchImpl = async (url, opts) => {
    if (opts.headers.Authorization === 'Bearer sk-aaa') return okJson(501, 6);
    return okJson(501, 334);
  };
  await new Promise((resolve) => {
    listeners.alarm[0]({ name: 'sample' });
    setTimeout(resolve, 100);
  });
  assert.equal(fetchCalls, 2, 'alarm 应触发采样');
});

test('settingsUpdated: 清理孤儿 latest/history 与失效 iconKeyId', async () => {
  storage.settings = { intervalMin: 10, iconKeyId: 'orphan' };
  storage.groups = [
    { id: 'g1', name: 'Packy 主账号', baseUrl: 'https://www.packyapi.net', adapter: 'packy',
      keys: [{ id: 'k1', name: '令牌 A', secret: 'sk-aaa' }] },
  ];
  storage.latest = { k1: { ok: true, used: 1, total: 501, remain: 500, pct: 100, today: 1, day: localDay(), at: 1, err: null }, orphan: { ok: true } };
  storage.history = { k1: {}, orphan: {} };
  fetchImpl = async (url, opts) => {
    if (opts.headers.Authorization === 'Bearer sk-aaa') return okJson(501, 5);
    throw new Error('unexpected ' + opts.headers.Authorization);
  };

  const resp = await sendMessage({ type: 'settingsUpdated' });
  assert.equal(resp.ok, true);
  assert.deepEqual(Object.keys(storage.latest), ['k1']);
  assert.deepEqual(Object.keys(storage.history), ['k1']);
  assert.equal(storage.settings.iconKeyId, null);
  assert.equal(storage.latest.k1.used, 5);
  assert.deepEqual(lastAction('setBadgeText'), { text: '' }, 'iconKeyId 已失效后应回到未配置空电池');
});

test('settingsUpdated 发生在采样进行中：不复活已删除密钥，并按新配置补采新密钥', async () => {
  storage.settings = { intervalMin: 10, iconKeyId: 'k1' };
  storage.groups = [
    { id: 'g1', name: 'Packy 主账号', baseUrl: 'https://www.packyapi.net', adapter: 'packy',
      keys: [{ id: 'k1', name: '令牌 A', secret: 'sk-aaa' }, { id: 'k2', name: '令牌 B', secret: 'sk-bbb' }] },
  ];
  storage.latest = {
    k1: { ok: true, used: 1, total: 501, remain: 500, pct: 100, today: 1, day: localDay(), at: 1, err: null },
    k2: { ok: true, used: 1, total: 501, remain: 500, pct: 100, today: 1, day: localDay(), at: 1, err: null },
  };
  storage.history = { k1: {}, k2: {} };

  let release;
  const gate = new Promise((resolve) => {
    release = resolve;
  });
  let gated = 0;
  fetchImpl = async (url, opts) => {
    if (gated < 2) {
      gated++;
      await gate;
    }
    const auth = opts.headers.Authorization;
    if (auth === 'Bearer sk-aaa') return okJson(501, 10);
    if (auth === 'Bearer sk-bbb') return okJson(501, 20);
    if (auth === 'Bearer sk-ccc') return okJson(501, 30);
    throw new Error('unexpected ' + auth);
  };

  const refreshP = sendMessage({ type: 'refresh' });
  await new Promise((r) => setTimeout(r, 10));

  // 模拟 options 保存：删除 k2、新增 k3（只写 groups/settings）
  storage.groups = [
    { id: 'g1', name: 'Packy 主账号', baseUrl: 'https://www.packyapi.net', adapter: 'packy',
      keys: [{ id: 'k1', name: '令牌 A', secret: 'sk-aaa' }, { id: 'k3', name: '令牌 C', secret: 'sk-ccc' }] },
  ];
  const settingsP = sendMessage({ type: 'settingsUpdated' });
  await new Promise((r) => setTimeout(r, 20));
  release();

  const [refreshResp, settingsResp] = await Promise.all([refreshP, settingsP]);
  assert.equal(refreshResp.ok, true);
  assert.equal(settingsResp.ok, true);
  assert.deepEqual(Object.keys(storage.latest).sort(), ['k1', 'k3'], '已删除的 k2 不应复活，新密钥 k3 应被补采');
  assert.deepEqual(Object.keys(storage.history).sort(), ['k1', 'k3']);
  assert.equal(storage.latest.k3.ok, true);
  assert.equal(storage.latest.k3.used, 30);
  assert.equal(fetchCalls, 4, '第一轮 2 个 + 按新配置补采 2 个');
});
