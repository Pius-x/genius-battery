import { loadState } from '../src/storage.js';
import { fmtMoney, fmtTick, hm, hmFromTs, niceStep, pad2 } from '../src/format.js';
import { expectedDaily } from '../src/stats.js';

const $ = (id) => document.getElementById(id);
const MAX_OFF = 29; // 近 30 天（含今天）
const DOW = ['周日', '周一', '周二', '周三', '周四', '周五', '周六'];

const app = {
  store: null,
  keyList: [],
  selectedKeyId: null,
  tab: 'curve',
  dayOffset: 0,
  range: 7,
  barItems: [],
  barExp: null,
};

// ---------- 日期工具 ----------
function dateOfOffset(off) {
  const d = new Date();
  d.setHours(0, 0, 0, 0);
  d.setDate(d.getDate() - off);
  return d;
}
function dayKeyOf(d) {
  return d.getFullYear() + '-' + pad2(d.getMonth() + 1) + '-' + pad2(d.getDate());
}
function shortDay(off) {
  const d = dateOfOffset(off);
  return pad2(d.getMonth() + 1) + '-' + pad2(d.getDate());
}
function dayLabel(off) {
  if (off === 0) return '今天';
  if (off === 1) return '昨天';
  return DOW[dateOfOffset(off).getDay()];
}

// ---------- 颜色（跟随浏览器深/浅色：读取 CSS 变量，主题变化时重绘） ----------
function tierKey(pct) {
  return pct >= 50 ? 'green' : pct >= 20 ? 'orange' : 'red';
}
function pctColor(pct) {
  return 'var(--' + tierKey(pct) + ')';
}
function cssVar(name, fallback) {
  const v = getComputedStyle(document.documentElement).getPropertyValue(name).trim();
  return v || fallback;
}
function chartPalette() {
  return {
    green: cssVar('--green', '#34d399'),
    orange: cssVar('--orange', '#f5a524'),
    red: cssVar('--red', '#f04d4d'),
    blue: cssVar('--blue', '#5aa9ff'),
    grid: cssVar('--grid', '#3a3d46'),
    tick: cssVar('--tick', '#7d8490'),
    unit: cssVar('--unit', '#6c737f'),
    chartBg: cssVar('--chart-bg', '#1c1e24'),
    barDim: cssVar('--bar-dim', 'rgba(52,211,153,.5)'),
    axis: cssVar('--muted', '#9aa0ab'),
  };
}
function tierColor(pct, C) {
  return C[tierKey(pct)];
}

// ---------- 状态读取 ----------
function buildKeyList(groups) {
  const list = [];
  for (const g of groups || []) {
    for (const k of g.keys || []) {
      list.push({ keyId: k.id, keyName: k.name || '未命名', groupName: g.name || '未命名分组' });
    }
  }
  return list;
}
function currentRecord() {
  if (!app.selectedKeyId || !app.store) return null;
  return app.store.latest[app.selectedKeyId] || null;
}
function currentHistory() {
  if (!app.selectedKeyId || !app.store) return {};
  return app.store.history[app.selectedKeyId] || {};
}
function seriesFor(off) {
  const hist = currentHistory();
  const key = dayKeyOf(dateOfOffset(off));
  const pts = hist[key] || [];
  return pts.map((p) => {
    const d = new Date(p.t);
    return [d.getHours() + d.getMinutes() / 60, p.today, !!p.reset];
  });
}

// ---------- 顶栏密钥切换 ----------
function closeKeyMenu() {
  $('keyMenu').style.display = 'none';
}

function renderKeyPicker() {
  const cur = app.keyList.find((k) => k.keyId === app.selectedKeyId) || null;
  $('keyLabel').textContent = cur
    ? cur.groupName + ' / ' + cur.keyName
    : app.keyList.length
      ? '选择密钥'
      : '未配置密钥';

  const menu = $('keyMenu');
  menu.innerHTML = '';
  if (!app.keyList.length) {
    closeKeyMenu();
    return;
  }
  for (const item of app.keyList) {
    const active = item.keyId === app.selectedKeyId;
    const row = document.createElement('div');
    row.className = 'item' + (active ? ' active' : '');
    row.dataset.id = item.keyId;

    const check = document.createElement('span');
    check.className = 'check';
    check.textContent = active ? '✓' : '';

    const txt = document.createElement('span');
    txt.className = 'txt';
    txt.textContent = item.groupName + ' / ' + item.keyName;

    row.append(check, txt);
    const rec = app.store && app.store.latest ? app.store.latest[item.keyId] : null;
    if (rec && rec.ok === true && rec.exhausted === true) {
      const tag = document.createElement('span');
      tag.className = 'item-tag';
      tag.textContent = '已用尽';
      row.appendChild(tag);
    }
    menu.appendChild(row);
  }
}

// 按浮层实际尺寸定位，避免长文案在右边缘被裁切；默认在数据点上方，空间不够时放到下方
function positionTip(tip, box, svg, px, py, W, H) {
  const rect = svg.getBoundingClientRect();
  const boxRect = box.getBoundingClientRect();
  if (!rect.width) return;
  const tw = tip.offsetWidth;
  const th = tip.offsetHeight;
  const centerX = rect.left - boxRect.left + (px / W) * rect.width;
  const anchorY = rect.top - boxRect.top + (py / H) * rect.height;
  const left = Math.max(4, Math.min(Math.max(4, boxRect.width - tw - 4), centerX - tw / 2));
  let top = anchorY - th - 10;
  if (top < 4) top = Math.min(Math.max(4, boxRect.height - th - 4), anchorY + 12);
  if (top < 4) top = 4;
  tip.style.left = left + 'px';
  tip.style.top = top + 'px';
}

// ---------- 当日曲线绘制 ----------
function showChartEmpty(msg) {
  const svg = $('chartSvg');
  const tip = $('chartTip');
  const box = $('chartBox');
  svg.style.display = 'none';
  tip.style.display = 'none';
  let empty = box.querySelector('.chart-empty');
  if (!empty) {
    empty = document.createElement('div');
    empty.className = 'chart-empty';
    box.appendChild(empty);
  }
  empty.textContent = msg;
}

function drawCurve(series, rec) {
  const svg = $('chartSvg');
  const tip = $('chartTip');
  const box = $('chartBox');
  const empty = box.querySelector('.chart-empty');
  if (empty) empty.remove();
  svg.style.display = 'block';
  tip.style.display = 'none';

  const W = 300, H = 140, L = 32, R = 8, T = 10, B = 22;
  const plotW = W - L - R, plotH = H - T - B;
  const maxV = Math.max(...series.map((d) => d[1]));
  const step = niceStep(maxV);
  let ymax = Math.ceil(maxV / step) * step;
  if (ymax <= 0) ymax = step;
  const x = (h) => L + (h / 24) * plotW;
  const y = (v) => T + (1 - v / ymax) * plotH;

  const C = chartPalette();
  const pct = rec && rec.ok === true ? rec.pct : 50;
  const color = tierColor(pct, C);

  let s =
    '<defs><linearGradient id="g" x1="0" y1="0" x2="0" y2="1">' +
    '<stop offset="0%" stop-color="' + color + '" stop-opacity=".35"/>' +
    '<stop offset="100%" stop-color="' + color + '" stop-opacity="0"/></linearGradient></defs>';

  for (let v = 0; v <= ymax + 1e-9; v += step) {
    const yy = y(v).toFixed(1);
    s +=
      '<line x1="' + L + '" y1="' + yy + '" x2="' + (W - R) + '" y2="' + yy +
      '" stroke="' + C.grid + '" stroke-width="' + (v === 0 ? 1 : 0.6) + '"' +
      (v === 0 ? '' : ' stroke-dasharray="2 2"') + '/>';
    s +=
      '<text x="' + (L - 5) + '" y="' + (parseFloat(yy) + 3) +
      '" fill="' + C.tick + '" font-size="8.5" text-anchor="end">' + fmtTick(v) + '</text>';
  }
  s += '<text x="2" y="' + (T + 3) + '" fill="' + C.unit + '" font-size="7.5" text-anchor="start">元</text>';

  [0, 6, 12, 18, 24].forEach((h) => {
    s +=
      '<text x="' + x(h).toFixed(1) + '" y="' + (H - 6) + '" fill="' + C.tick + '" font-size="8.5" text-anchor="middle">' +
      h + '点</text>';
  });

  const pts = series.map((d) => [x(d[0]), y(d[1])]);
  const line = pts.map((p, i) => (i ? 'L' : 'M') + p[0].toFixed(1) + ' ' + p[1].toFixed(1)).join(' ');
  const area =
    line + ' L' + x(series[series.length - 1][0]).toFixed(1) + ' ' + y(0) +
    ' L' + x(series[0][0]).toFixed(1) + ' ' + y(0) + ' Z';
  s += '<path d="' + area + '" fill="url(#g)"/>';
  s += '<path d="' + line + '" fill="none" stroke="' + color + '" stroke-width="2" stroke-linejoin="round" stroke-linecap="round"/>';

  // 额度重置点：竖虚线 + 空心点 + 标签（today 仍为当日累计，曲线不回落）
  series.forEach((d) => {
    if (!d[2]) return;
    const px = x(d[0]).toFixed(1);
    const py = y(d[1]).toFixed(1);
    s += '<line x1="' + px + '" y1="' + T + '" x2="' + px + '" y2="' + (T + plotH) + '" stroke="' + C.orange + '" stroke-width="0.8" stroke-dasharray="2 2" opacity=".8"/>';
    s += '<circle cx="' + px + '" cy="' + py + '" r="2.4" fill="' + C.chartBg + '" stroke="' + C.orange + '" stroke-width="1.4"/>';
    const anchor = parseFloat(px) > L + plotW * 0.75 ? 'end' : 'start';
    const tx = (parseFloat(px) + (anchor === 'end' ? -3 : 3)).toFixed(1);
    s += '<text x="' + tx + '" y="' + (T + 6) + '" fill="' + C.orange + '" font-size="7.5" text-anchor="' + anchor + '">额度重置</text>';
  });

  const lastPoint = series[series.length - 1];
  if (!lastPoint[2]) {
    // 末点是重置点时保留空心圆标记，不再叠加实心终点圆
    s += '<circle cx="' + pts[pts.length - 1][0].toFixed(1) + '" cy="' + pts[pts.length - 1][1].toFixed(1) + '" r="3" fill="' + color + '"/>';
  }
  s += '<line id="cx" x1="0" y1="' + T + '" x2="0" y2="' + (T + plotH) + '" stroke="' + C.axis + '" stroke-width="1" stroke-dasharray="2 2" visibility="hidden"/>';
  s += '<circle id="dot" cx="0" cy="0" r="3.2" fill="#fff" stroke="' + color + '" stroke-width="2" visibility="hidden"/>';
  svg.innerHTML = s;

  const cx = $('cx');
  const dot = $('dot');

  const showAt = (idx) => {
    const d = series[idx];
    const px = x(d[0]);
    const py = y(d[1]);
    cx.setAttribute('x1', px);
    cx.setAttribute('x2', px);
    cx.setAttribute('visibility', 'visible');
    dot.setAttribute('cx', px);
    dot.setAttribute('cy', py);
    dot.setAttribute('visibility', 'visible');
    tip.innerHTML =
      hm(d[0]) +
      (d[2] ? ' · <span class="orange">额度重置</span>' : '') +
      ' · 累计消耗 <b>¥' + d[1].toFixed(2) + '</b>';
    tip.style.display = 'block';
    positionTip(tip, box, svg, px, py, W, H);
  };
  const hide = () => {
    cx.setAttribute('visibility', 'hidden');
    dot.setAttribute('visibility', 'hidden');
    tip.style.display = 'none';
  };
  svg.onmousemove = (ev) => {
    const rect = svg.getBoundingClientRect();
    if (!rect.width) return;
    const sx = ((ev.clientX - rect.left) / rect.width) * W;
    let best = 0;
    let bestD = Infinity;
    series.forEach((d, i) => {
      const dd = Math.abs(x(d[0]) - sx);
      if (dd < bestD) {
        bestD = dd;
        best = i;
      }
    });
    showAt(best);
  };
  svg.onmouseleave = hide;
}

// ---------- 每日统计柱状图 ----------
function drawBars(items, exp) {
  app.barItems = items;
  app.barExp = exp || null;
  const svg = $('barSvg');
  const tip = $('barTip');
  tip.style.display = 'none';

  const W = 300, H = 140, L = 32, R = 8, T = 10, B = 20;
  const plotW = W - L - R, plotH = H - T - B;
  let maxV = Math.max(...items.map((d) => d.total));
  if (exp) maxV = Math.max(maxV, exp.daily);
  const step = niceStep(maxV || 1);
  let ymax = Math.ceil((maxV || 0.0001) / step) * step;
  if (ymax <= 0) ymax = step;
  const y = (v) => T + (1 - v / ymax) * plotH;
  const n = items.length;
  const slot = plotW / n;
  const bw = Math.max(2, Math.min(22, slot * 0.62));
  const C = chartPalette();
  let s = '';

  for (let v = 0; v <= ymax + 1e-9; v += step) {
    const yy = y(v).toFixed(1);
    s +=
      '<line x1="' + L + '" y1="' + yy + '" x2="' + (W - R) + '" y2="' + yy +
      '" stroke="' + C.grid + '" stroke-width="' + (v === 0 ? 1 : 0.6) + '"' +
      (v === 0 ? '' : ' stroke-dasharray="2 2"') + '/>';
    s +=
      '<text x="' + (L - 5) + '" y="' + (parseFloat(yy) + 3) +
      '" fill="' + C.tick + '" font-size="8.5" text-anchor="end">' + fmtTick(v) + '</text>';
  }
  s += '<text x="2" y="' + (T + 3) + '" fill="' + C.unit + '" font-size="7.5" text-anchor="start">元</text>';

  // 预期参考线：剩余额度 ÷ 当月剩余工作日数；线条与标签在柱子之后画（最上层），
  // 这样柱子再高也不会挡住线和标签；pointer-events="none" 避免干扰柱子悬停/点击
  let expLine = null;
  let expLabel = null;
  if (exp) {
    const ey = y(exp.daily).toFixed(1);
    const eyN = parseFloat(ey);
    expLine = ey;
    const lbl = '预期 ¥' + fmtMoney(exp.daily) + '/天 · 剩 ' + exp.workdaysLeft + ' 工作日';
    const ly = eyN < T + 12 ? eyN + 10 : eyN - 3;
    expLabel = { lbl, ly };
  }

  const labelStep = n <= 8 ? 1 : Math.ceil(n / 6);
  const labelIdx = [];
  for (let li = 0; li < n; li += labelStep) labelIdx.push(li);
  if (labelIdx[labelIdx.length - 1] !== n - 1) {
    if (n - 1 - labelIdx[labelIdx.length - 1] >= Math.ceil(labelStep / 2)) labelIdx.push(n - 1);
    else labelIdx[labelIdx.length - 1] = n - 1;
  }

  items.forEach((d, i) => {
    const cx = L + slot * (i + 0.5);
    const h = d.total > 0 ? Math.max((d.total / ymax) * plotH, 1.5) : 0;
    const top = T + plotH - h;
    if (h > 0) {
      const fill = i === n - 1 ? C.green : C.barDim;
      s += '<g class="bar" data-i="' + i + '">';
      s += '<rect x="' + (cx - bw / 2).toFixed(1) + '" y="' + top.toFixed(1) +
           '" width="' + bw.toFixed(1) + '" height="' + h.toFixed(1) + '" rx="' + Math.min(2.5, bw / 2).toFixed(1) +
           '" fill="' + fill + '"/>';
      if (d.reset) {
        s += '<circle cx="' + cx.toFixed(1) + '" cy="' + Math.max(T - 1, top - 3).toFixed(1) +
             '" r="1.6" fill="' + C.orange + '"/>';
      }
      s += '</g>';
    }
    if (labelIdx.indexOf(i) !== -1) {
      s += '<text x="' + cx.toFixed(1) + '" y="' + (H - 5) + '" fill="' + C.tick + '" font-size="8" text-anchor="middle">' +
           d.short + '</text>';
    }
  });
  if (expLine != null) {
    s += '<line x1="' + L + '" y1="' + expLine + '" x2="' + (W - R) + '" y2="' + expLine +
         '" stroke="' + C.blue + '" stroke-width="1.2" stroke-dasharray="3 2" pointer-events="none"/>';
  }
  if (expLabel) {
    s += '<text x="' + (L + 3) + '" y="' + expLabel.ly.toFixed(1) + '" fill="' + C.blue +
         '" stroke="' + C.chartBg + '" stroke-width="2.5" stroke-linejoin="round" paint-order="stroke" font-size="8.5" text-anchor="start" pointer-events="none">' +
         expLabel.lbl + '</text>';
  }
  svg.innerHTML = s;
}

function showBarTip(i) {
  const svg = $('barSvg');
  const tip = $('barTip');
  const box = $('barBox');
  const d = app.barItems[i];
  if (!d) return;
  const W = 300, H = 140, L = 32, R = 8, T = 10, B = 20;
  const plotW = W - L - R, plotH = H - T - B;
  const n = app.barItems.length;
  const slot = plotW / n;
  const cx = L + slot * (i + 0.5);
  let maxV = Math.max(...app.barItems.map((x) => x.total));
  if (app.barExp) maxV = Math.max(maxV, app.barExp.daily);
  const step = niceStep(maxV || 1);
  let ymax = Math.ceil((maxV || 0.0001) / step) * step;
  if (ymax <= 0) ymax = step;
  const h = d.total > 0 ? Math.max((d.total / ymax) * plotH, 1.5) : 0;
  const py = T + plotH - h;
  tip.innerHTML =
    (d.off === 0 ? '今天' : d.short) + ' · 消耗 <b>¥' + fmtMoney(d.total) + '</b>' +
    (d.reset ? ' · <span class="orange">含额度重置</span>' : '') +
    (app.barExp ? '<br><span class="blue">预期 ¥' + fmtMoney(app.barExp.daily) + '/天</span>' : '');
  tip.style.display = 'block';
  positionTip(tip, box, svg, cx, py, W, H);
}

// ---------- 渲染 ----------
function renderHero(rec) {
  // 额度已用尽：正常业务状态，不是采样失败 —— 0% 红环 + 剩余 ¥0，沿用上次成功读数的已用/今日消耗
  if (rec && rec.ok === true && rec.exhausted === true) {
    const red = 'var(--red)';
    $('ringArc').style.stroke = red;
    $('ringArc').setAttribute('stroke-dashoffset', '175.9');
    $('ringPct').textContent = '0%';
    $('ringPct').style.color = red;
    const hasTotal = typeof rec.total === 'number' && rec.total > 0;
    $('stRemain').innerHTML = '¥0' + (hasTotal ? ' <small>/ ' + rec.total + ' 元</small>' : '');
    $('stRemain').style.color = red;
    $('stUsed').textContent = typeof rec.used === 'number' ? '¥' + fmtMoney(rec.used) : '—';
    $('stToday').textContent = typeof rec.today === 'number' ? '+¥' + fmtMoney(rec.today) : '—';
    return;
  }

  if (!rec || rec.ok !== true) {
    $('ringArc').style.stroke = 'var(--line)';
    $('ringArc').setAttribute('stroke-dashoffset', '175.9');
    $('ringPct').textContent = '—';
    $('ringPct').style.color = '';
    $('stRemain').textContent = '—';
    $('stRemain').style.color = '';
    $('stUsed').textContent = '—';
    $('stToday').textContent = '—';
    return;
  }
  const pct = Math.max(0, Math.min(100, Math.round(rec.pct)));
  const color = pctColor(pct);
  $('ringArc').style.stroke = color;
  $('ringArc').setAttribute('stroke-dashoffset', (175.9 * (1 - pct / 100)).toFixed(1));
  $('ringPct').textContent = pct + '%';
  $('ringPct').style.color = color;
  const remain = typeof rec.remain === 'number' ? rec.remain : Math.max(0, rec.total - rec.used);
  $('stRemain').innerHTML = '¥' + fmtMoney(remain) + ' <small>/ ' + rec.total + ' 元</small>';
  $('stRemain').style.color = color;
  $('stUsed').textContent = '¥' + fmtMoney(rec.used);
  $('stToday').textContent = '+¥' + fmtMoney(rec.today || 0);
}

function renderCurve(rec) {
  const off = app.dayOffset;
  $('dayCur').innerHTML = shortDay(off) + '<span>' + dayLabel(off) + '</span>';
  $('dayPrev').disabled = off >= MAX_OFF;
  $('dayNext').disabled = off <= 0;
  $('btnToday').style.visibility = off > 0 ? 'visible' : 'hidden';

  if (!app.selectedKeyId) {
    showChartEmpty('尚未配置密钥');
    return;
  }
  if (rec && rec.ok === false) {
    showChartEmpty('采样失败，暂无曲线');
    return;
  }
  const series = seriesFor(off);
  if (!series.length) {
    showChartEmpty('当日暂无采样');
    return;
  }
  drawCurve(series, rec);
}

function renderStats(rec) {
  document.querySelectorAll('.range-btn').forEach((b) => {
    b.classList.toggle('active', Number(b.dataset.r) === app.range);
  });
  const emptyEl = $('statsEmpty');
  const showEmptyState = (msg) => {
    $('rangeRow').style.display = 'none';
    $('barBox').style.display = 'none';
    emptyEl.style.display = 'flex';
    emptyEl.textContent = msg;
  };

  if (!app.selectedKeyId) {
    showEmptyState('尚未配置密钥');
    return;
  }
  if (rec && rec.ok === false) {
    showEmptyState('采样失败，暂无历史数据');
    return;
  }
  if (!rec) {
    showEmptyState('暂无历史数据');
    return;
  }
  $('rangeRow').style.display = 'flex';
  $('barBox').style.display = 'block';
  emptyEl.style.display = 'none';

  const n = app.range;
  const hist = currentHistory();
  const todayKey = dayKeyOf(dateOfOffset(0));
  const items = [];
  let hasRecord = false;
  for (let off = n - 1; off >= 0; off--) {
    const dayKey = dayKeyOf(dateOfOffset(off));
    const series = hist[dayKey] || [];
    if (series.length) hasRecord = true;
    let total = 0;
    if (off === 0 && rec.day === todayKey) {
      total = typeof rec.today === 'number' ? rec.today : 0;
    } else if (series.length) {
      total = series[series.length - 1].today || 0;
    }
    const reset = series.some((p) => p.reset === true);
    items.push({ off, short: shortDay(off), total, reset });
  }
  if (!hasRecord) {
    showEmptyState('暂无历史数据');
    return;
  }
  drawBars(items, expectedDaily(rec, new Date()));
}

function render() {
  if (!app.store) return;
  renderKeyPicker();
  const rec = currentRecord();
  renderHero(rec);

  const failed = !!(rec && rec.ok === false);
  const exhausted = !!(rec && rec.ok === true && rec.exhausted === true);
  const strip = $('errStrip');
  strip.style.display = failed || exhausted ? 'block' : 'none';
  strip.classList.toggle('warn', exhausted);
  strip.textContent = failed
    ? '该密钥采样失败：' + (rec.err || '未知错误')
    : exhausted
      ? '该令牌额度已用尽，充值或额度重置后会自动恢复'
      : '';

  const interval = app.store.settings.intervalMin || 10;
  const atText = rec && rec.at ? '更新于 ' + hmFromTs(rec.at) : '尚未采样';
  $('footTime').textContent = atText + ' · 每 ' + interval + ' 分钟';

  document.querySelectorAll('.tab').forEach((t) => {
    t.classList.toggle('active', t.dataset.tab === app.tab);
  });
  $('paneCurve').style.display = app.tab === 'curve' ? 'block' : 'none';
  $('paneStats').style.display = app.tab === 'stats' ? 'block' : 'none';
  if (app.tab === 'curve') renderCurve(rec);
  else renderStats(rec);
}

async function reloadAndRender() {
  app.store = await loadState();
  app.keyList = buildKeyList(app.store.groups);
  const ids = new Set(app.keyList.map((k) => k.keyId));
  if (!app.selectedKeyId || !ids.has(app.selectedKeyId)) {
    const prefer = app.store.settings.iconKeyId;
    app.selectedKeyId = prefer && ids.has(prefer) ? prefer : app.keyList.length ? app.keyList[0].keyId : null;
  }
  render();
}

// ---------- 事件 ----------
$('keyBtn').addEventListener('click', (ev) => {
  ev.stopPropagation();
  if (!app.keyList.length) return;
  const menu = $('keyMenu');
  menu.style.display = menu.style.display === 'none' ? 'block' : 'none';
});

$('keyMenu').addEventListener('click', (ev) => {
  const item = ev.target.closest('.item');
  if (!item) return;
  const id = item.dataset.id || null;
  app.selectedKeyId = id;
  closeKeyMenu();
  // 记住顶部选择的密钥：写入 settings.iconKeyId，并让后台立即重绘工具栏图标（不触发采样）
  if (id && app.store) {
    app.store.settings = { ...app.store.settings, iconKeyId: id };
    chrome.storage.local.set({ settings: app.store.settings }).catch(() => {});
    chrome.runtime.sendMessage({ type: 'iconKeyUpdated' }).catch(() => {});
  }
  render();
});

document.addEventListener('click', (ev) => {
  if (!ev.target.closest('.key-pick')) closeKeyMenu();
});

document.addEventListener('keydown', (ev) => {
  if (ev.key === 'Escape') closeKeyMenu();
});

document.querySelectorAll('.tab').forEach((t) => {
  t.addEventListener('click', () => {
    app.tab = t.dataset.tab;
    render();
  });
});

$('dayPrev').addEventListener('click', () => {
  if (app.dayOffset < MAX_OFF) {
    app.dayOffset++;
    render();
  }
});
$('dayNext').addEventListener('click', () => {
  if (app.dayOffset > 0) {
    app.dayOffset--;
    render();
  }
});
$('btnToday').addEventListener('click', () => {
  app.dayOffset = 0;
  render();
});

document.querySelectorAll('.range-btn').forEach((b) => {
  b.addEventListener('click', () => {
    app.range = Number(b.dataset.r);
    render();
  });
});

$('barSvg').addEventListener('mousemove', (ev) => {
  const bar = ev.target.closest('.bar');
  if (!bar) {
    $('barTip').style.display = 'none';
    return;
  }
  showBarTip(Number(bar.getAttribute('data-i')));
});
$('barSvg').addEventListener('mouseleave', () => {
  $('barTip').style.display = 'none';
});
$('barSvg').addEventListener('click', (ev) => {
  const bar = ev.target.closest('.bar');
  if (!bar) return;
  const i = Number(bar.getAttribute('data-i'));
  const item = app.barItems[i];
  if (!item) return;
  app.dayOffset = item.off;
  app.tab = 'curve';
  render();
});

// 刷新按钮：请求中旋转，成功后换成 ✓ 并禁用 3 秒，之后恢复为刷新图标可再次点击
// 至少转一圈（800ms，与 CSS spin .8s 一致），请求再快也完整转完一圈才变 ✓
const MIN_SPIN_MS = 800;
let refreshTimer = null;
$('btnRefresh').addEventListener('click', async function () {
  const b = this;
  if (b.disabled || b.classList.contains('busy') || b.classList.contains('done')) return;
  clearTimeout(refreshTimer);
  b.classList.remove('done');
  b.classList.add('busy');
  b.disabled = true;
  b.title = '正在采样…';
  const startedAt = Date.now();
  let ok = false;
  try {
    const resp = await chrome.runtime.sendMessage({ type: 'refresh' });
    ok = !!(resp && resp.ok !== false);
  } catch {
    ok = false;
  }
  try {
    await reloadAndRender();
  } catch {
    // 渲染失败不影响按钮恢复
  }
  const remain = MIN_SPIN_MS - (Date.now() - startedAt);
  if (remain > 0) await new Promise((r) => setTimeout(r, remain));
  b.classList.remove('busy');
  if (ok) {
    b.classList.add('done');
    b.title = '刷新成功';
    refreshTimer = setTimeout(() => {
      b.classList.remove('done');
      b.disabled = false;
      b.title = '立即采样';
    }, 3000);
  } else {
    b.disabled = false;
    b.title = '刷新失败，点击重试';
  }
});

$('btnOptions').addEventListener('click', () => {
  chrome.runtime.openOptionsPage();
});

// 主题跟随浏览器：prefers-color-scheme 变化时重绘 SVG（内联颜色取自 CSS 变量）
const themeMq = window.matchMedia('(prefers-color-scheme: light)');
if (typeof themeMq.addEventListener === 'function') {
  themeMq.addEventListener('change', () => {
    if (app.store) render();
  });
}

reloadAndRender();
