// Service worker：alarm、采样、消息

import { adapters } from './src/adapters.js';
import { loadState, saveState, pruneHistory, DEFAULT_SETTINGS } from './src/storage.js';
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

async function sampleAll() {
  if (samplingPromise) return samplingPromise;

  samplingPromise = (async () => {
    const startedAt = Date.now();
    const state = await loadState();
    const jobs = [];

    for (const group of state.groups) {
      for (const key of group.keys || []) {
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
            recordSample(state, key.id, res, Date.now());
          })()
        );
      }
    }

    await Promise.allSettled(jobs);
    state.lastSampleAt = startedAt;
    pruneHistory(state.history, startedAt, 30);

    await saveState({
      latest: state.latest,
      history: state.history,
      lastSampleAt: state.lastSampleAt,
    });
    await updateAction(state);
    return { ok: true, at: startedAt };
  })();

  try {
    return await samplingPromise;
  } finally {
    samplingPromise = null;
  }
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
    (async () => {
      await ensureAlarm();
      const state = await loadState();
      await updateAction(state);
      const result = await sampleAll();
      sendResponse(result);
    })().catch((error) => sendResponse({ ok: false, err: (error && error.message) || String(error) }));
    return true;
  }

  return false;
});
