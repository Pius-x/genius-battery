// Service worker：alarm、采样、消息

import { adapters } from './src/adapters.js';
import { loadState, saveState, pruneHistory, pruneOrphans, DEFAULT_SETTINGS } from './src/storage.js';
import { recordSample } from './src/sample.js';
import { updateAction } from './src/action-icon.js';

let samplingPromise = null;

async function ensureAlarm() {
  const state = await loadState();
  const period = Number(state.settings.intervalMin) || DEFAULT_SETTINGS.intervalMin;
  const alarm = await chrome.alarms.get('sample');
  if (!alarm || alarm.periodInMinutes !== period) {
    await chrome.alarms.create('sample', { periodInMinutes: period });
  }
}

async function runSampleAll() {
  const startedAt = Date.now();
  const configState = await loadState();
  const results = [];
  const jobs = [];

  for (const group of configState.groups) {
    for (const key of group.keys || []) {
      const keyId = key.id;
      jobs.push(
        (async () => {
          const adapter = adapters[group.adapter || 'packy'];
          let res;
          if (!adapter) {
            res = { ok: false, err: '未知适配器：' + group.adapter };
          } else {
            try {
              res = await adapter.fetchUsage({ baseUrl: group.baseUrl, secret: key.secret });
            } catch (error) {
              res = { ok: false, err: (error && error.message) || String(error) };
            }
          }
          results.push({ keyId, res, at: Date.now() });
        })()
      );
    }
  }

  await Promise.allSettled(jobs);

  // 采样期间配置/存储可能已变化：重读最新状态，只合并仍存在的密钥，
  // 避免复活已删除密钥的数据、覆盖刚写入的新采样点或用旧配置重绘图标
  const fresh = await loadState();
  const liveIds = new Set();
  for (const group of fresh.groups) {
    for (const key of group.keys || []) liveIds.add(key.id);
  }
  for (const r of results) {
    if (liveIds.has(r.keyId)) recordSample(fresh, r.keyId, r.res, r.at);
  }
  fresh.lastSampleAt = startedAt;
  pruneHistory(fresh.history, startedAt, 30);
  pruneOrphans(fresh.latest, fresh.history, fresh.groups);

  await saveState({
    latest: fresh.latest,
    history: fresh.history,
    lastSampleAt: fresh.lastSampleAt,
  });
  await updateAction(fresh);
  return { ok: true, at: startedAt };
}

async function sampleAll() {
  if (samplingPromise) return samplingPromise;

  samplingPromise = runSampleAll();
  try {
    return await samplingPromise;
  } finally {
    samplingPromise = null;
  }
}

async function handleSettingsUpdated() {
  await ensureAlarm();

  // 清理已删除分组/密钥遗留的 latest / history，并修正失效的 iconKeyId
  const state = await loadState();
  pruneOrphans(state.latest, state.history, state.groups);
  const liveIds = new Set();
  for (const g of state.groups) {
    for (const k of g.keys || []) liveIds.add(k.id);
  }
  if (state.settings.iconKeyId && !liveIds.has(state.settings.iconKeyId)) {
    state.settings = { ...state.settings, iconKeyId: null };
    await saveState({ settings: state.settings });
  }
  await saveState({ latest: state.latest, history: state.history });
  await updateAction(state);

  // 保存时若有采样在途：先等它结束（它按最新配置丢弃已删除密钥），再按新配置补采一轮
  if (samplingPromise) {
    try {
      await samplingPromise;
    } catch {
      // 旧采样失败不阻塞重新采样
    }
  }
  return sampleAll();
}

chrome.runtime.onInstalled.addListener(async () => {
  const state = await loadState();
  await saveState({ settings: state.settings });
  await ensureAlarm();
  await updateAction(state);
  await sampleAll();
});

chrome.runtime.onStartup.addListener(async () => {
  await ensureAlarm();
  const state = await loadState();
  await updateAction(state);
  const intervalMs = (Number(state.settings.intervalMin) || DEFAULT_SETTINGS.intervalMin) * 60000;
  const last = state.lastSampleAt || 0;
  if (!last || Date.now() - last >= intervalMs) {
    await sampleAll();
  }
});

chrome.alarms.onAlarm.addListener((alarm) => {
  if (alarm.name === 'sample') {
    sampleAll().catch((error) => console.error('[genius-battery] sample failed:', error));
  }
});

chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (msg && msg.type === 'refresh') {
    sampleAll()
      .then((result) => sendResponse(result))
      .catch((error) => sendResponse({ ok: false, err: (error && error.message) || String(error) }));
    return true;
  }

  if (msg && msg.type === 'settingsUpdated') {
    handleSettingsUpdated()
      .then((result) => sendResponse(result))
      .catch((error) => sendResponse({ ok: false, err: (error && error.message) || String(error) }));
    return true;
  }

  // popup 顶栏切换密钥：只按新 settings.iconKeyId 重绘工具栏图标，不触发采样
  if (msg && msg.type === 'iconKeyUpdated') {
    (async () => {
      const state = await loadState();
      await updateAction(state);
      return { ok: true };
    })()
      .then((result) => sendResponse(result))
      .catch((error) => sendResponse({ ok: false, err: (error && error.message) || String(error) }));
    return true;
  }

  return false;
});

// Service worker 每次启动（包括在 chrome://extensions 点「重新加载」后）先用当前 storage 重绘工具栏图标，
// 不等下一次 alarm；这样旧版本遗留的 badge（如之前的 !）会立刻被纠正为「图标展示」密钥的当前状态
async function refreshActionFromStorage() {
  try {
    const state = await loadState();
    await updateAction(state);
  } catch (error) {
    console.error('[genius-battery] refresh action failed:', error);
  }
}

refreshActionFromStorage();
