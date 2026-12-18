// 工具栏图标（方案 C：圆环进度 + 自绘数字，不使用 Chrome badge）/ title

import { fmtMoney } from './format.js';

const TRACK_COLOR = '#4a4e58';
const EMPTY_RING_COLOR = '#8b909a';
const FAIL_COLOR = '#f04d4d';
const EXHAUSTED_TRACK_COLOR = '#9a2f2f';
const CENTER_BG = '#24262c';
const ICON_SIZES = [16, 32, 48];

export function tierColor(pct) {
  return pct >= 50 ? '#34d399' : pct >= 20 ? '#f5a524' : '#f04d4d';
}

/**
 * 计算图标/title 的最终状态（纯函数，可单测）
 * iconKind: 'ok' | 'exhausted'（额度已用尽，正常状态）| 'failed'（采样失败）| 'unconfigured'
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

  // 失败态 / 额度用尽只看当前图标展示密钥；其它密钥的状态不影响工具栏图标
  const iconFailed = !!(rec && rec.ok === false);
  const iconExhausted = !!(rec && rec.ok === true && rec.exhausted === true);

  let iconKind = 'unconfigured';
  if (!iconKey) iconKind = 'unconfigured';
  else if (iconFailed) iconKind = 'failed';
  else if (iconExhausted) iconKind = 'exhausted';
  else if (hasData) iconKind = 'ok';

  // 图标内数字：正常为剩余百分比整数；已用尽为 0；失败为 '!'；未配置不显示数字
  let iconText = '';
  if (iconKind === 'failed') iconText = '!';
  else if (iconKind === 'exhausted') iconText = '0';
  else if (iconKind === 'ok') iconText = String(pct);

  // 进度弧百分比：正常按 pct；已用尽 0；失败沿用上次成功的 pct（无数据则 0）；未配置 0
  const arcPct = iconKind === 'ok' ? pct : iconKind === 'failed' && hasData ? pct : 0;
  let color = null;
  if (iconKind === 'ok') color = tierColor(pct);
  else if (iconKind === 'failed') color = FAIL_COLOR;
  else if (iconKind === 'exhausted') color = FAIL_COLOR;

  let title = '天才电量';
  if (iconKey && iconGroup && (hasData || iconFailed || iconExhausted)) {
    title = '天才电量 · ' + iconGroup.name + '/' + iconKey.name;
    if (iconExhausted) {
      title += ' · 已用尽';
      if (typeof rec.total === 'number' && rec.total > 0) {
        title += '（剩余 ¥0 / ¥' + fmtMoney(rec.total) + '）';
      }
    } else if (hasData) {
      title +=
        ' · 剩余 ¥' +
        fmtMoney(remain) +
        ' / ¥' +
        fmtMoney(rec.total) +
        '（' +
        pct +
        '%）';
    }
  }
  if (iconFailed) title += ' · ⚠ 采样失败';

  return {
    hasData,
    pct,
    ratio,
    color,
    iconKind,
    iconText,
    arcPct,
    title,
    iconKeyId: iconKey ? iconKey.id : null,
  };
}

// 按目标像素尺寸原生绘制（不缩放，文字更清晰）：细环占满整个图标 + 大号数字 + 深色内盘
function drawRingIcon(size, st) {
  const canvas = new OffscreenCanvas(size, size);
  const ctx = canvas.getContext('2d');
  const cx = size / 2;
  const cy = size / 2;
  const lw = size * 0.115; // 16px 时约 1.8px；外径 = size/2，贴满整个图标
  const r = size / 2 - lw / 2;

  // 深色内盘：保证白色数字在浅色 / 深色工具栏上都清晰可读
  if (st.iconKind !== 'unconfigured') {
    ctx.fillStyle = CENTER_BG;
    ctx.beginPath();
    ctx.arc(cx, cy, size / 2, 0, Math.PI * 2);
    ctx.fill();
  }

  // 轨道环（未配置：亮灰；已用尽：暗红；其它：灰）
  ctx.lineWidth = lw;
  ctx.strokeStyle =
    st.iconKind === 'unconfigured'
      ? EMPTY_RING_COLOR
      : st.iconKind === 'exhausted'
        ? EXHAUSTED_TRACK_COLOR
        : TRACK_COLOR;
  ctx.beginPath();
  ctx.arc(cx, cy, r, 0, Math.PI * 2);
  ctx.stroke();

  if (st.iconKind === 'unconfigured') {
    return ctx.getImageData(0, 0, size, size);
  }

  // 进度圆弧（顶部 12 点方向顺时针）
  if (st.arcPct > 0) {
    ctx.strokeStyle = st.color || FAIL_COLOR;
    ctx.lineCap = 'round';
    ctx.beginPath();
    ctx.arc(cx, cy, r, -Math.PI / 2, -Math.PI / 2 + (st.arcPct / 100) * Math.PI * 2);
    ctx.stroke();
  }

  // 中心数字 / !（尽量放大：1–2 位 = 0.66×尺寸，3 位 = 0.43×尺寸，!=0.72×尺寸）
  const text = st.iconText || '';
  const fontSize = text.length >= 3 ? size * 0.43 : text === '!' ? size * 0.72 : size * 0.66;
  ctx.fillStyle = '#ffffff';
  ctx.textAlign = 'center';
  ctx.textBaseline = 'middle';
  ctx.font = '700 ' + fontSize + 'px "Segoe UI", "Microsoft YaHei UI", Arial, sans-serif';
  ctx.fillText(text, cx, cy + size * 0.03);

  return ctx.getImageData(0, 0, size, size);
}

export async function updateAction(state) {
  const st = computeActionState(state);

  const imageData = {};
  for (const size of ICON_SIZES) {
    imageData[size] = drawRingIcon(size, st);
  }
  await chrome.action.setIcon({ imageData });
  await chrome.action.setTitle({ title: st.title });
  // 方案 C 不使用 Chrome badge：清空（同时清掉旧版本遗留的 badge）
  await chrome.action.setBadgeText({ text: '' });
}
