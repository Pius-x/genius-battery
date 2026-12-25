import { loadState, saveState, maskSecret, makeId, INTERVALS } from '../src/storage.js';
import { adapters } from '../src/adapters.js';
import { fmtMoney } from '../src/format.js';

const $ = (id) => document.getElementById(id);
const ADAPTER_LIST = Object.values(adapters).map((a) => a.id);
const DEFAULT_BASE_URL = 'https://www.packyapi.net';

let draft = null;
let editingSecrets = new Set();
let unauthorizedOrigins = new Set();
let noticeTimer = null;
let toastTimer = null;
let pendingDelete = null;

function el(tag, cls) {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  return e;
}

function originOf(baseUrl) {
  try {
    return new URL(String(baseUrl || '').trim()).origin;
  } catch {
    return null;
  }
}

function showNotice(msg, kind) {
  const n = $('notice');
  if (noticeTimer) {
    clearTimeout(noticeTimer);
    noticeTimer = null;
  }
  if (!msg) {
    n.style.display = 'none';
    n.textContent = '';
    return;
  }
  n.className = 'notice ' + (kind || 'ok');
  n.textContent = msg;
  n.style.display = 'block';
  if (kind === 'ok') {
    noticeTimer = setTimeout(() => {
      n.style.display = 'none';
      n.textContent = '';
    }, 2500);
  }
}

function showToast(msg) {
  const toast = $('toast');
  $('toastText').textContent = msg;
  toast.classList.add('show');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => toast.classList.remove('show'), 1600);
}

// ---------- 删除二次确认弹层 ----------
function askDelete(title, desc, onConfirm) {
  pendingDelete = onConfirm;
  $('delTitle').textContent = title;
  $('delDesc').textContent = desc;
  $('delModal').style.display = 'flex';
}

function closeDeleteModal() {
  $('delModal').style.display = 'none';
  pendingDelete = null;
}

async function loadDraft() {
  const state = await loadState();
  draft = {
    settings: {
      intervalMin: Number(state.settings.intervalMin) || 10,
      iconKeyId: state.settings.iconKeyId || null,
    },
    groups: (state.groups || []).map((g) => ({
      id: g.id || makeId(),
      name: g.name || '',
      baseUrl: g.baseUrl || '',
      adapter: g.adapter || 'packy',
      keys: (g.keys || []).map((k) => ({ id: k.id || makeId(), name: k.name || '', secret: k.secret || '' })),
    })),
    latest: state.latest || {},
  };
  editingSecrets = new Set();
  $('intervalSel').value = String(draft.settings.intervalMin);
  // 只在空配置的草稿中预填，保存前不写入存储或发起采样。
  if (!draft.groups.length) {
    const group = { id: makeId(), name: '默认分组', baseUrl: DEFAULT_BASE_URL, adapter: 'packy', keys: [] };
    draft.groups.push(group);
    addKey(group);
    return;
  }
  renderGroups();
}

async function refreshPermissions() {
  const origins = [...new Set(draft.groups.map((g) => originOf(g.baseUrl)).filter(Boolean))];
  const next = new Set();
  for (const origin of origins) {
    let granted = false;
    try {
      granted = await chrome.permissions.contains({ origins: [origin + '/*'] });
    } catch {
      granted = false;
    }
    if (!granted) next.add(origin);
  }
  const changed =
    next.size !== unauthorizedOrigins.size || [...next].some((o) => !unauthorizedOrigins.has(o));
  unauthorizedOrigins = next;
  if (changed) renderGroups();
}

function renderGroups() {
  renderTopSummary();
  const wrap = $('groups');
  wrap.innerHTML = '';
  if (!draft.groups.length) {
    const empty = el('div', 'empty-hint');
    empty.textContent = '还没有分组，点击下方「+ 添加分组」开始配置';
    wrap.appendChild(empty);
    return;
  }
  for (const group of draft.groups) {
    wrap.appendChild(buildGroupCard(group));
  }
}

// ---------- 总剩余额度（多分组 → 顶部合计；单分组 → 分组卡片内） ----------
// 有上次成功数据的密钥都计入：成功按 remain，已用尽计 0，采样失败但保留上次成功字段的沿用旧值；
// 从未采样（无 latest 或无有效 total）的不计入。
function summarizeUsage(keys) {
  let remain = 0;
  let total = 0;
  let counted = 0;
  let stale = 0;
  for (const key of keys || []) {
    const rec = draft.latest ? draft.latest[key.id] : null;
    if (!rec || typeof rec.total !== 'number' || !(rec.total > 0)) continue;
    let r;
    if (rec.exhausted === true) r = 0;
    else if (typeof rec.remain === 'number') r = Math.max(0, rec.remain);
    else if (typeof rec.used === 'number') r = Math.max(0, rec.total - rec.used);
    else continue;
    remain += r;
    total += rec.total;
    counted++;
    if (rec.ok === false) stale++;
  }
  if (!counted || !(total > 0)) return null;
  remain = Math.round(remain * 1e6) / 1e6;
  total = Math.round(total * 1e6) / 1e6;
  const pct = Math.max(0, Math.min(100, Math.round((remain / total) * 100)));
  return { remain, total, pct, counted, stale };
}

function summaryColorVar(pct) {
  return pct < 20 ? 'var(--red)' : pct < 50 ? 'var(--orange)' : 'var(--green)';
}

function summaryFillClass(pct) {
  return pct < 20 ? 'red' : pct < 50 ? 'orange' : '';
}

function summaryMetaText(prefix, stat) {
  return prefix + '（' + stat.counted + ' 个有数据' + (stat.stale > 0 ? '，含 ' + stat.stale + ' 个沿用上次成功' : '') + '）';
}

// 多分组时在页面最上方显示全部分组的合计总剩余额度
function renderTopSummary() {
  const box = $('summary');
  const allKeys = draft.groups.flatMap((g) => g.keys || []);
  const stat = draft.groups.length > 1 && allKeys.length > 1 ? summarizeUsage(allKeys) : null;
  if (!stat) {
    box.style.display = 'none';
    box.innerHTML = '';
    return;
  }
  const color = summaryColorVar(stat.pct);
  box.innerHTML =
    '<div class="summary-head"><span class="summary-title">总剩余额度</span>' +
    '<span class="summary-right"><b style="color:' + color + '">¥' + fmtMoney(stat.remain) + '</b> / ¥' + fmtTotal(stat.total) + '</span></div>' +
    '<div class="summary-bar"><div class="summary-fill ' + summaryFillClass(stat.pct) + '" style="width:' + stat.pct + '%"></div></div>' +
    '<div class="summary-meta"><span>' + summaryMetaText('全部分组合计', stat) + '</span></div>';
  box.style.display = 'flex';
}

// 只有一个分组且密钥多于一条时，在该分组卡片内显示本分组总剩余额度
function buildGroupSummary(group) {
  if (draft.groups.length !== 1 || (group.keys || []).length <= 1) return null;
  const stat = summarizeUsage(group.keys);
  if (!stat) return null;
  const color = summaryColorVar(stat.pct);
  const wrap = el('div', 'group-summary');
  wrap.innerHTML =
    '<div class="group-summary-head"><span>分组总剩余额度</span>' +
    '<span><b style="color:' + color + '">¥' + fmtMoney(stat.remain) + '</b> / ¥' + fmtTotal(stat.total) + '</span></div>' +
    '<div class="summary-bar"><div class="summary-fill ' + summaryFillClass(stat.pct) + '" style="width:' + stat.pct + '%"></div></div>' +
    '<div class="group-summary-meta">本分组 ' + stat.counted + ' 个有数据密钥合计' +
    (stat.stale > 0 ? '（含 ' + stat.stale + ' 个沿用上次成功）' : '') + '</div>';
  return wrap;
}

function buildGroupCard(group) {
  const card = el('div', 'group');

  const head = el('div', 'group-head');
  const nameLbl = el('label', 'lbl');
  nameLbl.htmlFor = 'gname-' + group.id;
  nameLbl.textContent = '分组名';
  const nameInput = el('input', 'gname');
  nameInput.id = 'gname-' + group.id;
  nameInput.type = 'text';
  nameInput.placeholder = '分组名';
  nameInput.value = group.name;
  nameInput.addEventListener('input', () => {
    group.name = nameInput.value;
  });

  // 未授权状态标签（只显示状态，不重复展示适配器 / origin 文本）
  const chip = el('span', 'status-chip');
  const updateChip = () => {
    const origin = originOf(group.baseUrl);
    const unauth = !!origin && unauthorizedOrigins.has(origin);
    chip.style.display = unauth ? '' : 'none';
    chip.textContent = unauth ? '⚠ 未授权' : '';
  };

  const delGroup = el('button', 'del');
  delGroup.type = 'button';
  delGroup.textContent = '删除分组';
  delGroup.addEventListener('click', () => deleteGroup(group));

  head.append(nameLbl, nameInput, chip, delGroup);

  const urlRow = el('div', 'field-row');
  const lbl = el('label', 'lbl');
  lbl.htmlFor = 'gurl-' + group.id;
  lbl.textContent = 'Base URL';
  const urlInput = el('input', 'gurl');
  urlInput.id = 'gurl-' + group.id;
  urlInput.type = 'text';
  urlInput.placeholder = DEFAULT_BASE_URL;
  urlInput.value = group.baseUrl;
  urlInput.addEventListener('input', () => {
    group.baseUrl = urlInput.value;
    updateChip();
  });
  const adapterSel = el('select');
  adapterSel.title = '适配器';
  for (const id of ADAPTER_LIST) {
    const o = document.createElement('option');
    o.value = id;
    o.textContent = id;
    adapterSel.appendChild(o);
  }
  adapterSel.value = ADAPTER_LIST.includes(group.adapter) ? group.adapter : ADAPTER_LIST[0];
  adapterSel.addEventListener('change', () => {
    group.adapter = adapterSel.value;
  });
  urlRow.append(lbl, urlInput, adapterSel);

  const keyList = el('div', 'key-list');
  for (const key of group.keys) {
    keyList.appendChild(buildKeyRow(group, key));
  }

  const addKeyBtn = el('button', 'add-btn');
  addKeyBtn.type = 'button';
  addKeyBtn.textContent = '+ 添加密钥';
  addKeyBtn.addEventListener('click', () => addKey(group));

  updateChip();
  const groupSummary = buildGroupSummary(group);
  card.append(head, urlRow);
  if (groupSummary) card.append(groupSummary);
  card.append(keyList, addKeyBtn);
  return card;
}

function buildKeyRow(group, key) {
  const row = el('div', 'key-row');
  row.dataset.keyId = key.id;

  const main = el('div', 'key-main');

  const nameInput = el('input', 'kname');
  nameInput.type = 'text';
  nameInput.placeholder = '密钥名称';
  nameInput.value = key.name;
  nameInput.addEventListener('input', () => {
    key.name = nameInput.value;
  });

  const secretWrap = el('div', 'ksecret-wrap');
  if (editingSecrets.has(key.id)) {
    const secInput = el('input', 'ksecret-input');
    secInput.type = 'password';
    secInput.placeholder = '粘贴密钥';
    secInput.autocomplete = 'off';
    secInput.value = key.secret;
    secInput.addEventListener('input', () => {
      key.secret = secInput.value;
    });
    const eye = buildEyeButton(secInput);
    const done = el('button', 'mini-btn kdone');
    done.type = 'button';
    done.textContent = '完成';
    done.addEventListener('click', () => {
      key.secret = secInput.value.trim();
      editingSecrets.delete(key.id);
      renderGroups();
    });
    const copyEdit = buildCopyButton(key);
    secInput.addEventListener('input', () => {
      copyEdit.disabled = !secInput.value.trim();
    });
    secretWrap.append(secInput, eye, copyEdit, done);
  } else {
    const masked = el('span', 'ksecret');
    masked.textContent = maskSecret(key.secret) || '（未填写）';
    const edit = el('button', 'mini-btn keye');
    edit.type = 'button';
    edit.textContent = '编辑';
    edit.addEventListener('click', () => {
      editingSecrets.add(key.id);
      renderGroups();
      requestAnimationFrame(() => {
        const input = document.querySelector('.key-row[data-key-id="' + key.id + '"] .ksecret-input');
        if (input) input.focus();
      });
    });
    const copy = buildCopyButton(key);
    secretWrap.append(masked, copy, edit);
  }

  const del = el('button', 'kdel');
  del.type = 'button';
  del.textContent = '删除';
  del.addEventListener('click', () => deleteKey(group, key));

  main.append(nameInput, secretWrap, del);
  row.append(main, buildKeyUsage(key));
  return row;
}

// 密钥行下方的余额进度条：长度 = 剩余余额 / 总额，颜色按剩余档位，文字只显示剩余金额
function buildKeyUsage(key) {
  const wrap = el('div', 'key-usage');
  const bar = el('div', 'usage-bar');
  const fill = el('div', 'usage-fill');
  bar.appendChild(fill);
  const meta = el('span', 'usage-meta');

  const rec = draft.latest ? draft.latest[key.id] : null;
  if (!rec) {
    fill.classList.add('grey');
    fill.style.width = '0%';
    meta.textContent = '暂无采样数据';
  } else if (rec.ok === true && rec.exhausted === true) {
    fill.classList.add('red');
    fill.style.width = '0%';
    meta.innerHTML =
      '剩余 <b>¥0</b>' +
      (typeof rec.total === 'number' && rec.total > 0 ? ' / ¥' + fmtTotal(rec.total) : '');
  } else if (rec.ok !== true) {
    fill.classList.add('grey');
    fill.style.width = '0%';
    meta.classList.add('err');
    const err = rec.err || '未知错误';
    if (typeof rec.total === 'number' && rec.total > 0) {
      // 采样失败但保留上次成功数据：沿用上次成功值展示（也计入总剩余额度）
      const staleRemain =
        typeof rec.remain === 'number' ? Math.max(0, rec.remain) : Math.max(0, rec.total - (rec.used || 0));
      meta.innerHTML =
        '采样失败（' + err + '）<span class="stale-note"> · 沿用上次成功 剩余 ¥' +
        fmtMoney(staleRemain) + ' / ¥' + fmtTotal(rec.total) + '</span>';
    } else {
      meta.textContent = '最近一次采样失败（' + err + '）';
    }
  } else {
    const total = typeof rec.total === 'number' && rec.total > 0 ? rec.total : 0;
    const remain =
      typeof rec.remain === 'number' ? Math.max(0, rec.remain) : Math.max(0, total - (rec.used || 0));
    const pct = Math.max(0, Math.min(100, Math.round(typeof rec.pct === 'number' ? rec.pct : total > 0 ? (remain / total) * 100 : 0)));
    fill.style.width = pct + '%';
    if (pct < 20) fill.classList.add('red');
    else if (pct < 50) fill.classList.add('orange');
    meta.innerHTML = '剩余 <b>¥' + fmtMoney(remain) + '</b>' + (total > 0 ? ' / ¥' + fmtTotal(total) : '');
  }

  wrap.append(bar, meta);
  return wrap;
}

function fmtTotal(n) {
  if (typeof n !== 'number' || !Number.isFinite(n)) return '0';
  return Number.isInteger(n) ? String(n) : fmtMoney(n);
}

function buildEyeButton(input) {
  const eye = el('button', 'mini-btn keye');
  eye.type = 'button';
  eye.title = '显示 / 隐藏明文';
  eye.innerHTML =
    '<svg class="icon-eye" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="M2.5 12s3.5-6.5 9.5-6.5S21.5 12 21.5 12s-3.5 6.5-9.5 6.5S2.5 12 2.5 12z"/><circle cx="12" cy="12" r="2.7"/></svg>' +
    '<svg class="icon-eye-off" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="M2.5 12s3.5-6.5 9.5-6.5S21.5 12 21.5 12s-3.5 6.5-9.5 6.5S2.5 12 2.5 12z"/><circle cx="12" cy="12" r="2.7"/><path d="M4 4l16 16"/></svg>';
  eye.addEventListener('click', () => {
    const show = input.type === 'password';
    input.type = show ? 'text' : 'password';
    eye.querySelector('.icon-eye').style.display = show ? 'none' : 'block';
    eye.querySelector('.icon-eye-off').style.display = show ? 'block' : 'none';
  });
  return eye;
}

function buildCopyButton(key) {
  const copy = el('button', 'mini-btn kcopy');
  copy.type = 'button';
  copy.title = '复制密钥';
  copy.innerHTML =
    '<svg class="icon-copy" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">' +
    '<rect x="9" y="9" width="12" height="12" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/></svg>' +
    '<svg class="icon-check" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M20 6 9 17l-5-5"/></svg>';
  copy.disabled = !key.secret;
  copy.addEventListener('click', async () => {
    if (!key.secret) return;
    const ok = await copyText(key.secret);
    if (!ok) {
      showNotice('复制失败，请手动编辑复制', 'error');
      return;
    }
    copy.classList.add('copied');
    copy.title = '已复制';
    showToast('已复制密钥');
    setTimeout(() => {
      copy.classList.remove('copied');
      copy.title = '复制密钥';
    }, 1200);
  });
  return copy;
}

async function copyText(text) {
  try {
    if (navigator.clipboard && navigator.clipboard.writeText) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch {
    // 降级到 execCommand
  }
  try {
    const ta = document.createElement('textarea');
    ta.value = text;
    ta.style.position = 'fixed';
    ta.style.opacity = '0';
    document.body.appendChild(ta);
    ta.select();
    const ok = document.execCommand('copy');
    ta.remove();
    return ok;
  } catch {
    return false;
  }
}

function deleteGroup(group) {
  const label = group.name.trim() || '未命名分组';
  askDelete('删除分组「' + label + '」？', '分组下的所有密钥都会一并删除；点击「保存」后生效。', () => {
    draft.groups = draft.groups.filter((g) => g !== group);
    for (const k of group.keys) {
      editingSecrets.delete(k.id);
      if (draft.settings.iconKeyId === k.id) draft.settings.iconKeyId = null;
    }
    renderGroups();
  });
}

function deleteKey(group, key) {
  const label = key.name.trim() || '未命名';
  askDelete('删除密钥「' + label + '」？', '删除后点击「保存」才会生效；对应的采样记录也会被清理。', () => {
    group.keys = group.keys.filter((k) => k !== key);
    editingSecrets.delete(key.id);
    if (draft.settings.iconKeyId === key.id) draft.settings.iconKeyId = null;
    renderGroups();
  });
}

function addKey(group) {
  const key = { id: makeId(), name: '', secret: '' };
  group.keys.push(key);
  editingSecrets.add(key.id);
  renderGroups();
  requestAnimationFrame(() => {
    const input = document.querySelector('.key-row[data-key-id="' + key.id + '"] .kname');
    if (input) input.focus();
  });
}

function addGroup() {
  const group = { id: makeId(), name: '', baseUrl: '', adapter: ADAPTER_LIST[0] || 'packy', keys: [] };
  draft.groups.push(group);
  renderGroups();
  requestAnimationFrame(() => {
    const cards = document.querySelectorAll('.group');
    const last = cards[cards.length - 1];
    const input = last && last.querySelector('.gname');
    if (input) input.focus();
  });
}

function validate() {
  const errors = [];
  if (!INTERVALS.includes(Number(draft.settings.intervalMin))) errors.push('采样周期无效');

  if (draft.settings.iconKeyId) {
    const exists = draft.groups.some((g) => g.keys.some((k) => k.id === draft.settings.iconKeyId));
    if (!exists) draft.settings.iconKeyId = null;
  }
  if (!draft.groups.length) {
    // 允许清空配置
    return errors;
  }

  const seenGroupIds = new Set();
  const seenKeyIds = new Set();
  for (const g of draft.groups) {
    if (seenGroupIds.has(g.id)) errors.push('存在重复的分组 id，请删除重建该分组');
    seenGroupIds.add(g.id);
    const gname = g.name.trim() || '未命名分组';
    if (!g.name.trim()) errors.push('分组名不能为空');
    const url = g.baseUrl.trim();
    if (!/^https?:\/\//i.test(url)) {
      errors.push('分组「' + gname + '」的 Base URL 需以 http:// 或 https:// 开头');
    } else {
      try {
        new URL(url);
      } catch {
        errors.push('分组「' + gname + '」的 Base URL 不合法');
      }
    }
    if (!ADAPTER_LIST.includes(g.adapter)) errors.push('分组「' + gname + '」的适配器无效');
    for (const k of g.keys) {
      if (seenKeyIds.has(k.id)) errors.push('存在重复的密钥 id，请删除重建该密钥');
      seenKeyIds.add(k.id);
      if (!k.name.trim()) errors.push('分组「' + gname + '」下有密钥缺少名称');
      if (!k.secret.trim()) {
        errors.push('分组「' + gname + '」的密钥「' + (k.name.trim() || '未命名') + '」缺少 secret');
      }
    }
  }
  return errors;
}

async function onSave() {
  const errors = validate();
  if (errors.length) {
    showNotice(errors.join('；'), 'error');
    return;
  }

  const groups = draft.groups.map((g) => ({
    id: g.id,
    name: g.name.trim(),
    baseUrl: g.baseUrl.trim(),
    adapter: g.adapter,
    keys: g.keys.map((k) => ({ id: k.id, name: k.name.trim(), secret: k.secret.trim() })),
  }));
  let iconKeyId = draft.settings.iconKeyId || null;
  if (!iconKeyId) {
    // 没有指定时默认选第一个密钥，工具栏图标就有展示了；之后由 popup 顶栏切换决定
    const first = groups.flatMap((g) => g.keys)[0];
    if (first) iconKeyId = first.id;
  }
  const settings = {
    intervalMin: Number(draft.settings.intervalMin),
    iconKeyId,
  };

  // host 权限：必须在保存点击的用户手势内先同步调用 request（此前不能有任何 await），
  // 否则 Chrome 会报 "Must be called from a user gesture"；多个 origin 合并为一次请求
  const origins = [...new Set(groups.map((g) => originOf(g.baseUrl)).filter(Boolean))];
  const patterns = origins.map((origin) => origin + '/*');
  let requested = true;
  if (patterns.length) {
    try {
      requested = await chrome.permissions.request({ origins: patterns });
    } catch {
      requested = false;
    }
  }
  // request 返回 false 时逐个 contains，区分「原本已授权」与「本次被拒绝」的 origin
  const denied = [];
  for (const origin of origins) {
    let granted = requested;
    if (!granted) {
      try {
        granted = await chrome.permissions.contains({ origins: [origin + '/*'] });
      } catch {
        granted = false;
      }
    }
    if (!granted) denied.push(origin);
  }

  // 只写 groups / settings；latest/history 的孤儿清理与采样由后台串行处理，避免覆盖并发采样结果
  await saveState({ groups, settings });
  // 后台会清理已删除密钥的数据、重建 alarm、重绘图标并立即采样一次；不等待其采样结束，避免界面卡顿
  chrome.runtime.sendMessage({ type: 'settingsUpdated' }).catch(() => {});

  if (denied.length) {
    showNotice(denied.map((o) => '未授权 ' + o + '，该分组无法采样').join('；'), 'warn');
  } else {
    showNotice('已保存', 'ok');
  }

  const keepDenied = new Set(denied);
  unauthorizedOrigins = keepDenied;
  await loadDraft();
  await refreshPermissions();
}

$('intervalSel').addEventListener('change', function () {
  if (draft) draft.settings.intervalMin = Number(this.value);
});

$('addGroup').addEventListener('click', addGroup);

$('btnCancel').addEventListener('click', async () => {
  showNotice('');
  await loadDraft();
  await refreshPermissions();
});

$('btnSave').addEventListener('click', () => {
  onSave().catch((error) => showNotice((error && error.message) || String(error), 'error'));
});

$('delCancel').addEventListener('click', closeDeleteModal);
$('delModal').addEventListener('click', (ev) => {
  if (ev.target === $('delModal')) closeDeleteModal();
});
$('delConfirm').addEventListener('click', () => {
  const fn = pendingDelete;
  closeDeleteModal();
  if (fn) fn();
});
document.addEventListener('keydown', (ev) => {
  if (ev.key === 'Escape' && $('delModal').style.display !== 'none') closeDeleteModal();
});

(async () => {
  await loadDraft();
  await refreshPermissions();
})();
