// 工具栏电池图标 / badge / title

import { fmtMoney } from './format.js';

const STROKE_COLOR = '#8b909a';
const ICON_SIZES = [16, 32, 48];

export function tierColor(pct) {
  return pct >= 50 ? '#34d399' : pct >= 20 ? '#f5a524' : '#f04d4d';
}

export function badgeBg(pct) {
  return pct >= 50 ? '#2c7a5b' : pct >= 20 ? '#9a6718' : '#9a2f2f';
}

/**
 * 计算图标/badge/title 的最终状态（纯函数，可单测）
 */
export function computeActionState(state) {
  const settings = state.settings || {};
  const groups = state.groups || [];
  const latest = state.latest || {};

  let iconKey = null;
  let iconGroup = null;
  if (settings.iconKeyId) {
    for (const g of groups) {
      for (const k of g.keys || []) {
        if (k.id === settings.iconKeyId) {
          iconKey = k;
          iconGroup = g;
          break;
        }
      }
      if (iconKey) break;
    }
  }

  const rec = iconKey ? latest[iconKey.id] : null;
  const hasData = !!(
    rec &&
    typeof rec.used === 'number' &&
    typeof rec.total === 'number' &&
    rec.total > 0 &&
    typeof rec.pct === 'number'
  );
  const pct = hasData ? Math.max(0, Math.min(100, Math.round(rec.pct))) : null;
  const remain = hasData
    ? typeof rec.remain === 'number'
      ? Math.max(0, rec.remain)
      : Math.max(0, rec.total - rec.used)
    : 0;
  const ratio = hasData ? Math.max(0, Math.min(1, remain / rec.total)) : 0;

  let failCount = 0;
  for (const g of groups) {
    for (const k of g.keys || []) {
      const r = latest[k.id];
      if (r && r.ok === false) failCount++;
    }
  }

  let badgeText = '';
  let badgeBgColor = null;
  if (failCount > 0) {
    badgeText = '!';
    badgeBgColor = '#9a2f2f';
  } else if (hasData) {
    badgeText = pct + '%';
    badgeBgColor = badgeBg(pct);
  }

  let title = '天才电量';
  if (iconKey && iconGroup && hasData) {
    title =
      '天才电量 · ' +
      iconGroup.name +
      '/' +
      iconKey.name +
      ' · 剩余 ¥' +
      fmtMoney(remain) +
      ' / ¥' +
      fmtMoney(rec.total) +
      '（' +
      pct +
      '%）';
  }
  if (failCount > 0) title += ' · ⚠ ' + failCount + ' 个密钥采样失败';

  return {
    hasData,
    pct,
    ratio,
    color: hasData ? tierColor(pct) : null,
    badgeText,
    badgeBgColor,
    title,
    iconKeyId: iconKey ? iconKey.id : null,
  };
}

function drawBatteryIcon(size, ratio, color) {
  const canvas = new OffscreenCanvas(size, size);
  const ctx = canvas.getContext('2d');
  ctx.clearRect(0, 0, size, size);

  const scale = size / 24;
  const oy = (size - 15 * scale) / 2;
  ctx.save();
  ctx.translate(0, oy);
  ctx.scale(scale, scale);

  // 电池轮廓
  ctx.lineWidth = 1.5;
  ctx.strokeStyle = STROKE_COLOR;
  ctx.beginPath();
  ctx.roundRect(0.75, 0.75, 19, 13.5, 3);
  ctx.stroke();

  // 右侧端子
  ctx.fillStyle = STROKE_COLOR;
  ctx.beginPath();
  ctx.roundRect(20.6, 4.5, 2.4, 6, 1.2);
  ctx.fill();

  // 填充（0 时为空电池；有剩余但极少时至少 2px 可见）
  if (ratio > 0 && color) {
    const w = Math.max(2, Math.min(17, ratio * 17));
    ctx.fillStyle = color;
    ctx.beginPath();
    ctx.roundRect(2.5, 2.5, w, 10, 1.7);
    ctx.fill();
  }
  ctx.restore();
  return ctx.getImageData(0, 0, size, size);
}

export async function updateAction(state) {
  const st = computeActionState(state);

  const imageData = {};
  for (const size of ICON_SIZES) {
    imageData[size] = drawBatteryIcon(size, st.ratio, st.color);
  }
  await chrome.action.setIcon({ imageData });
  await chrome.action.setTitle({ title: st.title });
  await chrome.action.setBadgeText({ text: st.badgeText });
  if (st.badgeBgColor) {
    await chrome.action.setBadgeBackgroundColor({ color: st.badgeBgColor });
  }
  if (typeof chrome.action.setBadgeTextColor === 'function') {
    try {
      await chrome.action.setBadgeTextColor({ color: '#ffffff' });
    } catch {
      // 老版本 Chrome 不支持时忽略
    }
  }
}
