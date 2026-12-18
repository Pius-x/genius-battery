import { loadState, saveState, maskSecret, makeId, INTERVALS } from '../src/storage.js';
import { adapters } from '../src/adapters.js';

const $ = (id) => document.getElementById(id);
const ADAPTER_LIST = Object.values(adapters).map((a) => a.id);

let draft = null;
let editingSecrets = new Set();
let unauthorizedOrigins = new Set();
let noticeTimer = null;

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
  };
  editingSecrets = new Set();
  $('intervalSel').value = String(draft.settings.intervalMin);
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

function buildGroupCard(group) {
  const card = el('div', 'group');

  const head = el('div', 'group-head');
  const nameInput = el('input', 'gname');
  nameInput.type = 'text';
  nameInput.placeholder = '分组名';
  nameInput.value = group.name;
  nameInput.addEventListener('input', () => {
    group.name = nameInput.value;
  });

  const meta = el('span', 'hint group-meta');
  const updateMeta = () => {
    const origin = originOf(group.baseUrl);
    const unauth = origin && unauthorizedOrigins.has(origin);
    meta.textContent =
      group.adapter + ' · ' + (origin || '未填写 Base URL') + (unauth ? ' · ⚠ 未授权' : '');
    meta.classList.toggle('perm-warn', !!unauth);
  };

  const delGroup = el('button', 'del');
  delGroup.type = 'button';
  delGroup.textContent = '删除分组';
  delGroup.addEventListener('click', () => deleteGroup(group));

  head.append(nameInput, meta, delGroup);

  const urlRow = el('div', 'field-row');
  const lbl = el('span', 'lbl');
  lbl.textContent = 'Base URL';
  const urlInput = el('input', 'gurl');
  urlInput.type = 'text';
  urlInput.placeholder = 'https://www.packyapi.net';
  urlInput.value = group.baseUrl;
  urlInput.addEventListener('input', () => {
    group.baseUrl = urlInput.value;
    updateMeta();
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
    updateMeta();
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

  updateMeta();
  card.append(head, urlRow, keyList, addKeyBtn);
  return card;
}

function buildKeyRow(group, key) {
  const row = el('div', 'key-row' + (draft.settings.iconKeyId === key.id ? ' primary' : ''));
  row.dataset.keyId = key.id;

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
    const done = el('button', 'mini-btn');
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
    secretWrap.append(secInput, copyEdit, done);
  } else {
    const masked = el('span', 'ksecret');
    masked.textContent = maskSecret(key.secret) || '（未填写）';
    const edit = el('button', 'mini-btn');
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

  // 当前工具栏图标展示的密钥（由 popup 顶栏最后选择决定，此处只读标记）
  let tag = null;
  if (draft.settings.iconKeyId === key.id) {
    tag = el('span', 'ktag');
    tag.textContent = '工具栏图标';
    tag.title = '当前工具栏图标展示的密钥（在 popup 顶栏切换密钥即可更换）';
  }

  const del = el('button', 'kdel');
  del.type = 'button';
  del.textContent = '删除';
  del.addEventListener('click', () => deleteKey(group, key));

  row.append(nameInput, secretWrap);
  if (tag) row.append(tag);
  row.append(del);
  return row;
}

function buildCopyButton(key) {
  const copy = el('button', 'mini-btn kcopy');
  copy.type = 'button';
  copy.title = '复制密钥';
  copy.innerHTML =
    '<svg class="icon-copy" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">' +
    '<rect x="9" y="9" width="12" height="12" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/></svg>' +
    '<svg class="icon-check" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4"><path d="M20 6 9 17l-5-5"/></svg>';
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
  if (!window.confirm('确定删除分组「' + label + '」吗？')) return;
  draft.groups = draft.groups.filter((g) => g !== group);
  for (const k of group.keys) {
    editingSecrets.delete(k.id);
    if (draft.settings.iconKeyId === k.id) draft.settings.iconKeyId = null;
  }
  renderGroups();
}

function deleteKey(group, key) {
  group.keys = group.keys.filter((k) => k !== key);
  editingSecrets.delete(key.id);
  if (draft.settings.iconKeyId === key.id) draft.settings.iconKeyId = null;
  renderGroups();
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

(async () => {
  await loadDraft();
  await refreshPermissions();
})();
