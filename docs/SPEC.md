# 血条余额（genius-battery）实现规格 v1.0

> 给执行 agent：本文件是实现的唯一事实源。先读本文件，再打开 `prototype/` 下的三个定稿原型（看视觉效果与交互），然后按第 9 节「实施步骤」逐阶段实现并自测。
> 需求、命名、交互口径已由用户确认，不要自行增删功能；有歧义以 `prototype/` 表现和本文件为准。

---

## 0. 项目信息

| 项 | 值 |
|---|---|
| 显示名（扩展 `name`、界面标题） | **血条余额** |
| 项目名 / 仓库名 | `genius-battery` |
| 代码位置 | 扩展在仓库 `extension/` 目录（加载已解压扩展时选这一层）；Windows 托盘应用在 `tray/`（第 14 节）；原型在 `prototype/` |
| 形态 | Chrome 扩展，**Manifest V3**，纯原生 HTML/CSS/JS，**无构建、无依赖、无远程脚本**（MV3 CSP 禁止远程代码，图表用原生 SVG 手绘） |
| 目标浏览器 | Chrome（MV3 兼容，建议 110+）；只做 Chrome，不做 Firefox |
| 入口 | 工具栏图标（圆环 + 自绘百分比）+ 点击弹出 popup 小窗 + 设置页（options）；**不打开网页、不起本地服务** |
| 与其它系统的关系 | 独立运行，不读写其它工具的数据文件 |

---

## 1. 需求定稿（用户确认，必须全部满足）

1. **多分组**：一组 = 一个 Base URL + 一个适配器（adapter）；分组可增删改。不同分组的 Base URL 可不同。
2. **多密钥**：每个分组下可添加多个密钥；密钥共用该分组的 Base URL。可以添加、删除、编辑密钥名称/内容。
3. **采样周期**：设置页全局一个下拉，选项 `5 / 10 / 20 / 30 / 60 / 120` 分钟，**默认 10 分钟**。
4. **工具栏图标**：圆环进度 + 中心自绘百分比数字（不使用 Chrome badge，圆环尽量占满整个图标，见 `prototype/toolbar-icons.html` 方案 C）；进度 = popup 顶栏最后选择的密钥（`settings.iconKeyId`）的剩余百分比；悬停 title 显示「血条余额 · 分组名/密钥名 · 剩余 ¥x / ¥y（z%）」。档位颜色：≥50% 绿、20–50% 橙、<20% 红（与 popup 环形图同阈值同色值）。失败 `!` 仅针对当前图标展示密钥。
5. **图标展示密钥**：不再在设置页提供「图标展示」勾选（也不显示任何只读标记）；由 popup 顶栏最后选择的密钥决定（选择会持久化到 `settings.iconKeyId`，并在切换时通知后台立即重绘图标）。保存设置时若 `iconKeyId` 为空则默认取第一个密钥。未配置时为灰色空环、无数字。
6. **Popup 小窗**（点击工具栏图标弹出，宽 360px，无圆角无外层边框，见 `prototype/popup-history.html`）：
   - 顶栏：`🔋 血条余额` + **顶栏密钥切换按钮**（显示当前 `分组名 / 密钥名`，宽度随文本自适应，点击展开候选菜单，点击某项直接切换并收起）+ 右侧**仅图标的刷新按钮**（请求中转圈，至少转一圈 800ms；成功后换成 ✓ 图标并禁用 3 秒，之后恢复可点击）
   - **主题**：跟随浏览器 `prefers-color-scheme` 自动切换深色/浅色两套配色（不提供手动切换按钮）；图表 SVG 颜色从 CSS 变量读取，系统主题变化时监听 `matchMedia` 重绘
   - **同一屏只展示当前选中的这一个密钥**，不把所有密钥平铺同屏
   - 主区：**68px 小环形电量**（环内显示百分比 + 「剩余」）+ 右侧三行（剩余 ¥x / 总额、已用、今日消耗）
   - **今日累计消耗折线图**：X 轴 0/6/12/18/24 点刻度；**Y 轴左侧有数字刻度**（按当日最大累计消耗取整取 nice step，顶部标「元」，水平虚线网格）；**鼠标悬停**出现垂直虚线 + 高亮点 + 浮层「HH:MM · 累计消耗 ¥x.xx」；移出隐藏；今日且 Y 轴上限已覆盖今日上限时显示今日上限水平参考线（不改变 Y 轴上限）
   - 错误态：当前密钥最近一次采样失败时显示红色错误条（`该密钥采样失败：<错误信息>`），环形/数值显示 `—`，曲线显示「采样失败，暂无曲线」
   - 底栏：`⚙ 设置`（打开 options 页）+ 右侧 `更新于 HH:MM · 每 N 分钟`
7. **设置页**（见 `prototype/options.html`）：
   - 采样周期下拉（6 个选项，默认 10）
   - 每个分组卡片：分组名、Base URL、适配器下拉（v1 只有 `packy`）、删除分组；密钥列表（每条：名称、掩码 secret、复制按钮、编辑按钮、删除；当前图标展示密钥行保留浅绿高亮）；`+ 添加密钥`
   - 底部 `+ 添加分组`、`取消`、`保存`
   - 说明文字：密钥只保存在本机 `chrome.storage`，只用于请求所属分组的 Base URL；列表只显示掩码
8. **通用化**：不止 Packy。通过适配器层实现，v1 实现 `packy` 适配器；其它站点后续可通过 `custom` 适配器扩展（v1 可只留接口，不必做 UI）。
9. **不打开网页**：一切都在扩展 popup / options 内完成。
10. **当日曲线回看**：Popup「当日曲线」tab 可回看近 30 天（日期导航 `‹ 12-18 今天 ›` 整体居中，右侧「回到今天」）；历史日显示 `00:00 – 24:00` 整天曲线；图表尺寸与每日统计保持一致（`viewBox 0 0 300 140`）。**今日曲线的今日上限参考线**（滚动版：`(当前剩余 + 今日已用) ÷ 含今天剩余工作日数`）：只在按当天累计消耗算出的 Y 轴上限已覆盖今日上限时显示；当天消耗低时不显示，且不因参考线拉大 Y 轴。
11. **每日统计**：Popup「每日统计」tab：区间 `近 7 天 / 近 14 天 / 近 30 天`；柱状图（Y 轴刻度 + 悬停 + 今天柱高亮 + 点击柱子跳到当日曲线）；不显示汇总卡与明细列表，不显示今日上限线。
12. **额度重置处理**：同一天内读数回落视为额度重置：当日累计消耗 `today = prevToday + used`（不回落、不丢重置前当天消耗），该采样点记 `reset: true`；曲线在重置点画橙色竖虚线 + 空心点 +「额度重置」标签，柱状图该日柱顶加橙点。

---

## 2. 扩展清单与权限（`manifest.json`）

```json
{
  "manifest_version": 3,
  "name": "血条余额",
  "version": "0.2.0",
  "description": "在工具栏用圆环图标显示 API 额度余量，点击查看当日消耗曲线与每日统计",
  "permissions": ["storage", "alarms", "clipboardWrite"],
  "optional_host_permissions": ["https://*/*", "http://*/*"],
  "background": { "service_worker": "background.js", "type": "module" },
  "action": {
    "default_popup": "popup/popup.html",
    "default_title": "血条余额",
    "default_icon": { "16": "icons/icon16.png", "32": "icons/icon32.png", "48": "icons/icon48.png", "128": "icons/icon128.png" }
  },
  "options_page": "options/options.html",
  "icons": { "16": "icons/icon16.png", "32": "icons/icon32.png", "48": "icons/icon48.png", "128": "icons/icon128.png" }
}
```

- host 权限是**运行时**按用户填的 Base URL 申请的（`chrome.permissions.request({ origins: [origin + "/*"] })`），不要写死 `<all_urls>` 进 `host_permissions`。
  - `origin` 用 `new URL(baseUrl).origin`（如 `https://www.packyapi.net`）。保存设置时对每个用到的新 origin 申请；用户拒绝时提示「未授权 <origin>，该分组无法采样」并保留分组但标为未授权/失败。
  - 注意：`chrome.permissions.request` 必须在用户手势（点击保存按钮）中调用；**保存回调里先同步调用一次 `request({ origins: [...全部 origin + '/*'] })`（此前不能有 `await`，否则失去用户手势）**，多个 origin 合并为一次授权框；拒绝后再用 `contains` 逐个判断未授权项。
- `icons/*.png`：用电池图形（绿填充）生成 16/32/48/128 PNG；实现时可先写一个生成脚本（如用 canvas 页面 / 手写简单 PNG，或任何可用方式）。工具栏动态图标由代码用 canvas 绘制，不依赖这些静态文件。

---

## 3. 数据模型（`chrome.storage.local`）

```json
{
  "settings": { "intervalMin": 10, "iconKeyId": "k1" },
  "groups": [
    {
      "id": "g1",
      "name": "Packy 主账号",
      "baseUrl": "https://www.packyapi.net",
      "adapter": "packy",
      "keys": [
        { "id": "k1", "name": "令牌 A", "secret": "sk-..." },
        { "id": "k2", "name": "令牌 B", "secret": "sk-..." }
      ]
    }
  ],
  "latest": {
    "k1": {
      "ok": true,
      "used": 5.09,
      "total": 501,
      "remain": 495.91,
      "pct": 99,
      "today": 5.09,
      "day": "2026-12-18",
      "at": 1797578220000,
      "err": null
    },
    "k3": { "ok": false, "used": null, "total": null, "remain": null, "pct": null, "today": null,
            "day": "2026-12-18", "at": 1797578000000, "err": "HTTP 401 ..." }
  },
  "history": {
    "k1": {
      "2026-12-18": [
        { "t": 1797577200000, "today": 0.567 },
        { "t": 1797578220000, "today": 5.09 },
        { "t": 1797582000000, "today": 6.29, "reset": true }
      ]
    }
  },
  "lastSampleAt": 1797578220000
}
```

约定：
- `id` 可用 `crypto.randomUUID()` 或时间戳+随机；`settings.iconKeyId` 全局唯一，指向某个 `key.id`。
- `secret` **只存本地 storage**；UI（设置页列表、popup、title）只显示掩码：保留前 6 位 + 10 个圆点 + 后 4 位（如 `sk-65k••••••••••V8ve`），长度不足 10 时全部 `•`。**禁止**把 secret 打进 console 日志 / 错误消息。
- `history` 按 keyId → 日期（本地时区 `YYYY-MM-DD`）→ 采样点数组（`t` 毫秒时间戳，`today` = 当天累计消耗；`reset: true` 表示该点是当天内额度重置后的首个采样点，普通点省略该字段）；保留最近 **30 天**（裁剪更早的日期）；同一天按 `t` 升序、去重（同一 `t` 覆盖）。
- `latest[k].pct` = `Math.round(remain / total * 100)`（0–100 截断）；`remain = max(0, total - used)`。
- `lastSampleAt` 记录最近一次开始采样的时间（用于启动补采判断）。

---

## 4. 适配器层（`src/adapters.js`）

导出 registry，如：

```js
export const adapters = {
  packy: {
    id: 'packy',
    name: 'packy',
    async fetchUsage({ baseUrl, secret, fetchImpl }) { /* 返回 { ok, used, total, periodStart?, resetPeriod?, err } */ }
  }
  // custom: 预留
};
```

### 4.1 `packy` 适配器（v1 唯一实现）

- 请求：`GET ${baseUrl.replace(/\/+$/, '')}/api/usage/token/`
  - Header：`Authorization: Bearer ${secret}`、`Accept: application/json`
  - 超时：`AbortSignal.timeout(15000)`
- 成功响应（HTTP 200，`payload.code === true`）：
  - `data.total_granted`、`data.total_available`（单位 token；**1 元 = 500000 token**）
  - `total = total_granted / 500000`；`used = (total_granted - total_available) / 500000`
  - 名称字段 `data.name`（可忽略/记录）
  - `data.quota_period_start`、`data.quota_reset_period`（周期信息，可用于调试/未来判断；v1 今日/重置算法见第 5 节，不依赖它们）
- 失败：
  - HTTP 非 2xx 或 `payload.code !== true`：
    - 错误消息取 `payload?.error?.message || payload?.message || ('HTTP ' + status)`（实测 401 时响应体形如 `{"error":{"code":"","message":"[sk-...] 该令牌额度已用尽 ...","type":"packy_api_error"}}`）
    - **额度已用尽识别**：消息中匹配 `/额度已用尽|RemainQuota\s*=\s*-/` → 返回 `{ ok: false, exhausted: true, err }`；额度用尽是正常业务状态（令牌额度耗尽），不按采样失败处理
    - 其它失败返回 `{ ok: false, exhausted: false, err: 'HTTP ' + status + ' ' + message }`
  - 网络错误/超时：`{ ok: false, err: '请求超时（15 秒）' }` / `{ ok: false, err: error.message }`
- 429 限流：按失败记录（err 写明 `HTTP 429`），**不要**在同一次采样里循环重试；等下一个采样周期。
- 其它站点：v1 的 UI 适配器下拉只列 `packy`；`adapters.js` 留出扩展点即可（不做 `custom` UI）。

---

## 5. 采集、今日消耗与重置规则

### 5.1 Service worker（`background.js`）

- 事件：
  - `chrome.runtime.onInstalled`：初始化默认 `settings`（若空：`intervalMin: 10, iconKeyId: null`）、`ensureAlarm()`、可选立即采样。
  - `chrome.runtime.onStartup`：`ensureAlarm()`；检查 `lastSampleAt`，若 `Date.now() - lastSampleAt >= intervalMin*60000`（或从未采样）→ 立即 `sampleAll()`（覆盖「浏览器关闭超过一个周期」的补采）。
  - `chrome.alarms.onAlarm`（name=`sample`）：`sampleAll()`。
  - `chrome.runtime.onMessage`：
    - `{ type: 'refresh' }` → `await sampleAll()` → 返回 `{ ok, at }`（popup 刷新按钮用；可只采全部密钥，简单可靠）
    - 其它消息按需。
- `ensureAlarm()`：`chrome.alarms.get('sample')` 不存在或周期不符 → `chrome.alarms.create('sample', { periodInMinutes: settings.intervalMin })`。设置页保存后调用 `ensureAlarm()`（可在 options 页直接调用 `chrome.alarms`，或发消息给 background 让它做——推荐发消息 `{type:'settingsUpdated'}`）。
- `sampleAll()`：
  - 读 `settings/groups/latest/history`。
  - 对每个分组的所有密钥 `Promise.allSettled`（每个 fetch 有 15s 超时，总耗时远低于 MV3 service worker 的 30s 空闲超时）。
  - 每个密钥拿到适配器结果后更新 `latest[keyId]` 与 `history[keyId][today]`（算法见 5.2）。
  - 写回 storage；调用 `updateAction()` 重绘图标（见第 6 节）。
  - 写 `lastSampleAt = Date.now()`。
- 并发防重：采样进行中再收到 refresh/alarm 时，共用同一次进行中的 Promise（简单 in-memory guard）。

### 5.2 今日消耗（today）与重置处理

对某密钥本次成功读数 `used`（本周期累计已用，元）：

- 取该密钥「上一次的读数」：优先 `latest[keyId].used`（最近一次成功值，**不论日期**）。
- 设当天本地日期字符串 `day = YYYY-MM-DD`。
- 计算规则（按顺序判断）：
  1. **无上一次读数**（首次成功）→ `today = used`（从 0 起），`reset = false`。
  2. **`used < 上一次 used - 1e-9`** → 视为**额度重置 / 换新周期**：
     - 若 `prevDay === day`（同一天内重置）→ `today = prevToday + used`（**保留重置前当天已用的部分，当日累计不回落**），并给本采样点打 `reset: true` 标记。
     - 若 `prevDay !== day`（跨天后回落）→ `today = used`（新的一天从本次读数起算），`reset = false`。
  3. 否则（读数未回落）：
     - 若上一次读数的日期 `prevDay === day`：`today = prevToday + (used - prevUsed)`。
     - 若 `prevDay !== day`（跨天后的第一条）：`today = max(0, used - prevUsed)`。
       - 例：昨天收在 185.4，今天第一次读到 190 → 今日消耗 = 4.6。昨天无数据/首次则按规则 1。
- 判定「上一次读数」时，失败记录不覆盖 `used/today`（只把 `ok:false, err` 写入 `latest[keyId]` 的失败态，**保留**上一次成功的 `used/total/today` 供图标与曲线继续展示；popup 见 `ok === false` 时显示错误条 + 数值 `—`）。
  - 推荐结构：失败时 `{ ...prevLatest, ok:false, err, at: now }`（保留 used/total/remain/pct/today，`ok` 变 false）。
  - popup 判断：`latest.ok === false` → 显示错误条 + 数值 `—`；`ok === true` → 正常显示。
- **额度已用尽（exhausted）**：适配器返回 `exhausted: true` 时，`recordSample` 记为正常状态而非失败：
  - `latest[keyId] = { ok:true, exhausted:true, used: 上次成功值或 null, total: 上次成功值或 null, remain:0, pct:0, today: 上次成功值或 null, day: 上次日期或今天, at: now, err:null }`
  - **不追加 history 点**（没有新的消耗读数）
  - 下次采样恢复正常（充值 / 额度重置）后，按正常成功路径覆盖 `exhausted` 标记
- 把本次点追加到 `history[keyId][day]`：`{ t: now, today }`（`today` 是该次采样时的当天累计消耗，`reset:true` 时带 `reset`）；若已存在同 `t` 覆盖。跨天时 `history` 的新一天从第一条 `today` 开始。
- `latest[keyId]` 成功时写入：`{ ok:true, used, total, remain: max(0,total-used), pct: clamp(round(remain/total*100),0,100), today, day, at: now, err: null }`。
- 数值精度：`used / total / remain / today` 保留 6 位小数（token ÷ 500000 的最小粒度 0.000002）。

> 注：例如某周期接口读数从 300 回落到 2.77、总额度变 501，即触发回落规则。**同一天内**发生重置时 today 不回落（`prevToday + used`），曲线/柱状图用 `reset:true` 标出重置点；跨天后的回落按新一天 `used` 起算。

### 5.3 曲线数据

- Popup 画图：用 `history[keyId][今天]` 的点（`t` → 本地时间小时浮点 `h = hours + minutes/60`；`y = today`）。
- 若今天无点：显示「今日暂无采样」。
- 若点只有 1 个：画一个点（线段自然退化，仍显示坐标轴与点）。
- X 轴范围固定 0–24，Y 轴上限 = `ceil(maxToday / step) * step`，`step` 取 1/2/5×10^n 的 nice step（参见 `prototype/popup.html` 的 `niceStep`）。

---

## 6. 工具栏图标（`src/action-icon.js` + background）

### 6.1 何时更新
- 每次 `sampleAll()` 结束后；
- 设置保存后（iconKeyId / 分组 / 密钥变化）；
- `onStartup` / `onInstalled` 初始化后（用已有 storage 重绘）。

### 6.2 画什么（方案 C：圆环进度 + 自绘数字，不使用 Chrome badge）

> 原型见 `prototype/toolbar-icons.html`（方案 C 定稿）。Chrome 原生 badge 固定在图标右下角且字号不可调，会遮挡图标，因此图标改为自绘。

- **按目标像素尺寸原生绘制**（16 / 32 / 48 各自直接按像素坐标绘制，**不做 `ctx.scale(size/32)` 缩放**，文字更清晰、数字可以真正放大）：
  - `cx = cy = size/2`，线宽 `lw = size * 0.115`（16px 时约 1.8px），半径 `r = size/2 - lw/2`，外径 = `size/2` **贴满整个图标**。
  - **深色内盘** `#24262c`：非未配置状态下先画整圆填充（半径 `size/2`），保证白色数字在浅色 / 深色 Chrome 工具栏上都清晰可读；未配置时不画内盘。
  - 轨道环：整圆描边，颜色 `#4a4e58`（未配置时为 `#8b909a`；已用尽时为暗红 `#9a2f2f`）。
  - 进度弧：从顶部 12 点方向（`-π/2`）顺时针画 `pct%` 对应的圆弧，`lineCap = 'round'`，颜色按三档：`pct >= 50` → `#34d399`；`20 <= pct < 50` → `#f5a524`；`pct < 20` → `#f04d4d`。
  - 中心数字：白色粗体，居中（`textAlign center` / `textBaseline middle`，`y = cy + size*0.03`）；字号按尺寸取比例：1–2 位 `size * 0.66`（16px 时约 10.6px，是能塞进 16px 图标的较大字号）、3 位 `size * 0.43`、`!` 为 `size * 0.72`；未配置不显示数字。
  - 背景说明：Chrome 工具栏图标槽位固定 16px 逻辑尺寸（高 DPI 屏用 32px/48px 图，物理更清晰），图标本身无法再放大。
- **不使用 Chrome badge**：每次 `updateAction` 都调用 `chrome.action.setBadgeText({ text: '' })` 清空（同时清掉旧版遗留的 badge）；不调用 `setBadgeBackgroundColor`。
- 状态（`computeActionState` 返回 `iconKind` / `iconText` / `arcPct` / `color`）：
  - `ok`：`iconKind='ok'`、`iconText=String(pct)`、`arcPct=pct`、`color=tierColor(pct)`。
  - `exhausted`（仅当前图标展示密钥额度已用尽 `latest[k].ok === true && exhausted === true`，正常业务状态）：`iconKind='exhausted'`、`iconText='0'`、`arcPct=0`、`color='#f04d4d'`；轨道环暗红 `#9a2f2f`；title ` · 已用尽（剩余 ¥0 / ¥total）`（无 total 时仅 ` · 已用尽`）。不是失败，不显示 `!`。
  - `failed`（仅当前图标展示密钥 `latest[k].ok === false`）：`iconKind='failed'`、`iconText='!'`、`color='#f04d4d'`、`arcPct` 沿用上次成功的 `pct`（无成功数据则 0）。其它密钥失败**不影响**工具栏图标。
  - `unconfigured`（无 `iconKeyId` / 找不到密钥 / 无 latest）：`iconKind='unconfigured'`、`iconText=''`、`arcPct=0`、`color=null` → 灰色空环。
- title（`chrome.action.setTitle({ title })`）：
  - 正常：`血条余额 · ${group.name}/${key.name} · 剩余 ¥${remain} / ¥${total}（${pct}%）`（金额保留 1~3 位，参见 fmtMoney：>=100 一位小数、>=1 两位、否则三位）
  - 额度已用尽：`血条余额 · ${group.name}/${key.name} · 已用尽`（有 total 时追加 `（剩余 ¥0 / ¥${total}）`）
  - 图标展示密钥采样失败：后面追加 ` · ⚠ 采样失败`；若此前无成功数据则 title 为 `血条余额 · ${group.name}/${key.name} · ⚠ 采样失败`
  - 未配置：`血条余额`

---

## 7. Popup（`popup/popup.html|css|js`）

- 打开时从 `chrome.storage.local` 读 `groups / settings / latest / history`；**不要**每次打开都自动打接口（读缓存渲染即可）；点「刷新」按钮发 `{type:'refresh'}` 给 background 并等待返回后重读 storage 再渲染。
- 刷新按钮（`#btnRefresh`，仅图标）：点击后禁用并旋转（`.busy`，`.icon-refresh` 旋转）**至少一圈（800ms，与 CSS spin .8s 一致）**——请求再快也要完整转完一圈，耗时超过 800ms 则转完为止；成功后切换为 ✓ 图标（`.done`，`.icon-check` 显示）并禁用 3 秒，3 秒后恢复刷新图标与可点击状态；失败时恢复可点击并给出 title 提示。
- 主题跟随浏览器：`@media (prefers-color-scheme: light)` 切换 CSS 变量（深/浅两套配色），`matchMedia('(prefers-color-scheme: light)').addEventListener('change', ...)` 时重绘 SVG 图表；无手动主题切换按钮。
- 顶栏密钥切换：原「密钥」标签 + 下拉框已移除，改为顶栏标题后的切换按钮（`#keyBtn`，`#keyLabel` 显示 `分组名 / 密钥名`，宽度随文本自适应，最大 170px 超出省略）；点击展开 `#keyMenu` 候选菜单（列出 `groups × keys` 所有密钥，当前项绿色 ✓，最大高 210px 可滚动），点击某项直接切换并收起；点击外部或按 Esc 关闭。默认选中 `settings.iconKeyId` 对应的密钥（若为空选第一个密钥）；无密钥时显示「未配置密钥」，点击不展开。切换只重绘展示，不发请求。
- 数据展示（见 `prototype/popup-history.html`，定稿）：
  - 环形：68×68，viewBox 0 0 68 68，`r=28`，`stroke-width=7`，`stroke-dasharray=175.9`，`stroke-dashoffset = 175.9 * (1 - pct/100)`；环色同档位色（≥50 绿 / 20–50 橙 / <20 红），环内百分比字号 **13px** + 9px「剩余」。
  - 右侧三行：剩余 `¥x <small>/ total 元</small>`（主色 + 16px）、已用 `¥x`、今日消耗 `+¥x`。
  - 下方 Tab：`当日曲线` / `每日统计`（默认「当日曲线」）。两个面板固定 `height: 196px; overflow: hidden`，切换时 popup 总高不变化。
  - **当日曲线**（`#paneCurve`）：
    - 日期导航：`‹  12-18 今天  ›` 作为一组水平居中，`‹`/`›` 每次 ±1 天；`‹` 最多回看 29 天前（近 30 天）；右侧绝对定位「回到今天」（off=0 时隐藏）。
    - 图表：`viewBox 0 0 300 140`；L=32,R=8,T=10,B=22；Y 轴刻度数字 + 虚线网格；单位「元」画在左上角 `x=2,y=T+3`（避免与顶部刻度数字重叠）；X 轴 0/6/12/18/24 点；hover 十字虚线 + 点 + 浮层 `HH:MM · 累计消耗 ¥x.xx`；重置点浮层 `HH:MM · 额度重置 · 累计消耗 ¥x.xx`。
    - 数据取 `history[keyId][日期 YYYY-MM-DD]`，点 `{t, today, reset?}` → 小时浮点 `h` 与 `y=today`；`reset:true` 的点画橙色竖虚线 + 空心圆点 + 顶部「额度重置」小字（靠近右边缘时标签右对齐）。
    - **今日上限参考线（仅今天 `off === 0`）**：`今日上限 = (当前剩余额度 + 今日已用) ÷ 含今天剩余工作日数`（`expectedDaily(rec, new Date())`：`workdaysFromToday` 从今天（含）到月底按周一至周五计数，今天非工作日则从下一个工作日起算；`exhausted` / 无 `total` / 含今天剩余工作日为 0 时无值）。「剩余 + 今日已用」= 今天开始前的余额，**同一天内今日上限固定**（不随当天继续消费变化），跨天按最新余额与剩余工作日重算。**Y 轴上限 `ymax` 只按当天累计消耗最大值计算，不因参考线改变**；仅当 `exp.daily > 0 && exp.daily <= ymax`（`src/stats.js` 的 `visibleExpectedDaily(rec, ymax, new Date())`）时绘制：蓝色（`--blue`）水平虚线 + 左对齐标签 `今日上限 ¥x · 剩 N 工作日`（`paint-order="stroke"` + 图表底色描边），画在曲线与重置点最上层并设 `pointer-events="none"`；不满足条件或历史回看日不绘制。当天消耗低（Y 轴上限 < 今日上限）时既不画线也不拉大 Y 轴，保证曲线变化清晰可见。
    - 空态：今天无点显示「当日暂无采样」；记录为失败态显示「采样失败，暂无曲线」；无密钥显示「尚未配置密钥」。
  - **每日统计**（`#paneStats`）：
    - 区间按钮 `近 7 天 / 近 14 天 / 近 30 天`（默认 7），按钮高 24px。
    - 柱状图：`viewBox 0 0 300 140`；L=32,R=8,T=10,B=20；Y 轴刻度 + 虚线网格 + 左上角「元」；每个自然日一根柱（今天高亮 `--green`，其余 `--bar-dim`），柱高 = 当日累计消耗（`history` 当日最后一个点的 `today`；今天优先用 `latest.today`）；颜色全部取自 CSS 变量以适配深浅主题。
    - 有 `reset:true` 点的日期：柱顶加橙色圆点，悬停浮层追加「含额度重置」。
    - 悬停柱子：`日期 · 消耗 ¥x.xx` + 可选「含额度重置」；点击柱子 → 切到「当日曲线」并定位到那一天。
    - 每日统计不显示今日上限线（只在当日曲线中按需显示）。
    - 失败态：隐藏区间按钮与柱图，显示「采样失败，暂无历史数据」；无记录显示「暂无历史数据」；无密钥显示「尚未配置密钥」。
    - 不显示区间合计 / 日均 / 最高 汇总卡，也不显示每日明细列表。
  - 错误条：`latest[keyId].ok === false` → `display:block`，文案 `该密钥采样失败：${err}`；数值区显示 `—`，环形灰色、曲线显示「采样失败，暂无曲线」。
  - **额度已用尽态**（`latest[keyId].ok === true && exhausted === true`，正常业务状态，不是错误）：
    - 环形：0%（红色；`stroke-dashoffset = 175.9`），环内 `0%`
    - 剩余 `¥0`（若保留上次 `total` 则 `¥0 / 501 元`）；已用 / 今日消耗沿用上次成功值，无数据则 `—`
    - 提示条使用中性警告样式（`.err-strip.warn`，橙色，不是红色错误），文案 `该令牌额度已用尽，充值或额度重置后会自动恢复`
    - 当日曲线照常按 `history` 绘制（无点显示「当日暂无采样」）；每日统计照常绘制（无历史显示「暂无历史数据」）；不显示红色错误条、不显示「采样失败」
    - 顶栏密钥菜单里该密钥项追加小标签「已用尽」
  - 底栏：`⚙ 设置` 点击 `chrome.runtime.openOptionsPage()`；右侧 `更新于 ${HH:MM} · 每 ${intervalMin} 分钟`（`更新于` 取 `latest[keyId].at` 的本地 HH:MM；无数据则 `尚未采样`）。
- 窗口尺寸：宽度 360px（`body` / `.app` 均 360px）；Chrome 原生 popup 窗口不能改圆角，因此不做圆角、不加外层留白和额外边框。高度自适应（不设固定高，但两个 tab 面板等高 196px）。

## 8. 设置页（`options/options.html|css|js`）

- 读 storage 渲染；编辑全部在内存；点「保存」才写回 storage。
- 采样周期下拉：6 个选项，值 5/10/20/30/60/120 分钟；默认 10。
- 页面不重复标题（没有卡片内的 `.win-head`）；底部有脚注说明（密钥存储说明 + 进度条 / 总剩余额度口径）。
- **总剩余额度进度条**（`#summary` 顶部卡片 / `.group-summary` 分组内卡片）：仅当全部密钥总数 > 1 时显示（单条密钥隐藏）。
  - 多个分组（`groups.length > 1`）：在 `.win-body` 最上方显示**总剩余额度**（全部分组合计）—— 左侧标题 `总剩余额度`、右侧 `¥x / ¥y`（剩余数字按档位着色）、进度条（宽度 = 合计剩余 / 合计总额）、小字 `全部分组合计（N 个有数据[，含 M 个沿用上次成功]）`；各分组卡片内不再显示分组合计。
  - 只有一个分组（`groups.length === 1`）且该组密钥 > 1：顶部不显示，在该分组卡片内 Base URL 行下方、密钥列表上方显示 `分组总剩余额度 ¥x / ¥y`，小字 `本分组 N 个有数据密钥合计[（含 M 个沿用上次成功）]`。
  - 合计口径（`summarizeUsage`）：遍历当前分组的密钥，读取 `draft.latest[key]`，有有效 `total > 0` 的计入；**采样失败但保留上次成功数据的也计入**（`ok:false` 且 `remain/used/total` 仍在，`stale` 计数 +1）；已用尽（`exhausted:true`）`remain` 计 0、`total` 照算；从未采样（无 latest 或无有效 total）不计入；无任何可计入数据时不显示。
  - 颜色按合计剩余比例档位（≥50% 绿 / 20–50% 橙 / <20% 红）；不参与保存。
- 分组卡片：
  - 分组头：`分组名` 标签 + 可编辑 input、`⚠ 未授权` 状态标签（仅未授权时显示）、`删除分组`（红色；点击弹二次确认弹层，确认后移除；若该组含 `iconKeyId` 对应密钥则清空 iconKeyId）
  - Base URL 行：`Base URL` 标签 + input（需校验 `http(s)://` 开头）、适配器下拉（只有 `packy`）
  - 密钥行：两层结构——第一行：名称 input（自适应宽度）、secret（**password 类型 input** 或掩码显示 + 编辑按钮，编辑态有眼睛按钮切换明文/密文）、复制按钮（绿色、`navigator.clipboard.writeText` 复制明文 secret，失败降级 `execCommand('copy')`，成功后图标短暂变 ✓ 并弹底部 toast「已复制密钥」）、`删除`（红色）；第二行：**余额进度条**（见下）
  - 无「图标展示」单选、无「工具栏图标」文字标记、密钥行无高亮。
  - `+ 添加密钥`：向该组追加空密钥行（内存 id）
  - `+ 添加分组`：追加空分组（在卡片下方）
- **余额进度条**（每密钥行一行 `.key-usage`，`.usage-fill` 宽度 = **剩余余额 / 总额** 的百分比，余额越少条越短；颜色按剩余档位：剩余 ≥50% 绿 / 20–50% 橙 / <20% 红）：
  - 正常：条宽 = 剩余百分比，颜色按档位，右侧 `剩余 ¥x / ¥y`（不显示百分比）
  - 已用尽（`exhausted:true`）：条宽 0（红色），`剩余 ¥0 / ¥y`
  - 采样失败（`ok:false`）：灰条 0，红色说明；若该 key 保留上次成功数据（`total > 0`）显示 `采样失败（<err>）` + 灰色 ` · 沿用上次成功 剩余 ¥x / ¥y`，否则显示 `最近一次采样失败（<err>）`
  - 无记录：灰条 0，`暂无采样数据`
  - 数据来自 `state.latest[keyId]`；进度条不参与保存。
- 样式跟随浏览器深浅主题（`prefers-color-scheme`）：浅色下分组卡片 `--panel-2` 与密钥行 `--row-bg` 拉开层次；输入 focus 有蓝色 focus ring；保存 / 取消按钮栏 `position: sticky; bottom: 0` 吸底。
- 保存流程：
  1. 校验：至少一个分组？可以允许空（清空配置）；每个分组要 name、合法 baseUrl；每个密钥要 name、secret；重复 id 处理。
  2. 生成最终 `groups` / `settings`（`iconKeyId`），在保存点击回调里**先同步调用一次** `chrome.permissions.request({ origins: [...全部 origin + '/*'] })`（此前不能有 `await`，否则失去用户手势）；返回 false 时再用 `contains` 逐个判断哪些 origin 未授权。被拒绝的 origin 记录为未授权，保存后提示「未授权 <origin>，该分组无法采样」并在该分组上标出「⚠ 未授权」。
  3. 仅写 `chrome.storage.local.set({ groups, settings })`；发 `{type:'settingsUpdated'}` 给 background：background 清理已删除密钥对应的 `latest` / `history`、重建 alarm、重绘图标、立即采样一次（`latest/history` 的写入统一由 background 串行处理，避免与采样互相覆盖）。保存成功提示（如页面顶部 toast「已保存」）。
- 「取消」：重载 storage 丢弃编辑。
- 样式照 `prototype/options-v2.html`（定稿原型）。

---

## 9. 文件结构建议

```
genius-battery/
├── extension/                  # Chrome MV3 扩展（加载已解压扩展选这一层）
│   ├── manifest.json
│   ├── background.js           # service worker (type: module)
│   ├── src/
│   │   ├── storage.js          # 默认值、读取/写入、裁剪 history、掩码工具
│   │   ├── format.js           # fmtMoney / niceStep / hm 等纯格式化函数
│   │   ├── stats.js            # 含今天剩余工作日 + 今日上限 + 参考线可见性（纯函数）
│   │   ├── adapters.js         # packy 适配器 + registry（预留 custom）
│   │   ├── sample.js           # today/重置算法、recordSample（可单测纯函数）
│   │   └── action-icon.js      # 画圆环图标、设 title（含纯状态计算 computeActionState）
│   ├── popup/
│   │   └── popup.html  popup.css  popup.js
│   ├── options/
│   │   └── options.html  options.css  options.js
│   ├── icons/  icon16.png icon32.png icon48.png icon128.png
│   ├── scripts/gen-icons.mjs   # 生成 icons/*.png（无依赖，手写 PNG）
│   └── tests/                  # Node 单测（仓库根目录 node --test，或 cd extension && node --test）
├── tray/                       # Windows 托盘应用（C# / .NET 10 WinForms，独立运行；见第 14 节）
│   ├── BloodBarTray.csproj
│   ├── Program.cs  Models.cs  Storage.cs  Logic.cs
│   ├── IconPainter.cs  Theme.cs  Startup.cs  UiControls.cs
│   ├── PopupForm.cs  SettingsForm.cs  TrayContext.cs
│   ├── SelfTest.cs  Preview.cs
├── docs/SPEC.md
├── README.md
└── prototype/...（不改；新功能原型见 prototype/popup-history.html）
```

---

## 10. 实施步骤（逐阶段验收，可先后给用户看）

1. **脚手架**：`extension/manifest.json` + `extension/icons/`（`node extension/scripts/gen-icons.mjs` 生成）+ `extension/background.js` → `chrome://extensions` 开启开发者模式 →「加载已解压的扩展程序」→ 选 `extension/` 目录 → 加载成功、无错误、工具栏出现图标。
2. **存储 + 适配器 + 纯算法**：`storage.js`、`format.js`、`stats.js`、`adapters.js`（packy）、`sample.js` 的纯函数 `computeToday(prev, used, day)`；用 Node 单测覆盖（首次 / 同天递增 / 跨天 / 同天重置累加 / 跨天回落 / history 裁剪 / 掩码 / 适配器解析 / 今日上限 / 参考线可见性）。
3. **background**：alarm 创建/重建、`onInstalled/onStartup`、`sampleAll()`、`refresh` 消息、`settingsUpdated` 消息、`lastSampleAt` 补采。
4. **工具栏图标**：`action-icon.js` 动态绘制圆环 + 自绘数字 + title（状态：正常三档/失败!/未配置）。
5. **popup**：照 `prototype/popup-history.html` 实现（顶栏密钥切换、环形、三行、Tab、日期导航回看 30 天、当日曲线含重置标记与按尺度条件显示的今日上限线、每日统计柱状图、刷新、设置、错误条、底部时间）。
6. **options**：照 `prototype/options.html` 实现；增删分组/密钥、密钥复制按钮、采样周期、保存 + 权限申请 + 触发采样（图标展示密钥由 popup 顶栏选择决定）。
7. **联调自测**（清单见第 11 节）。

---

## 11. 验收清单（手工，在 Chrome 上加载真实扩展后逐条过）

- [ ] `chrome://extensions` 加载无报错；工具栏出现圆环图标，初始为灰色空环
- [ ] 设置页能加分组（Base URL = `https://www.packyapi.net`，适配器 packy）、加 2 个密钥并保存；保存时弹出该域名权限授权；授权后自动采样一次，工具栏图标出现圆环 + 中心数字，hover 有 title；密钥行复制按钮能复制明文 secret
- [ ] popup 顶栏切换密钥后记住选择（重新打开 popup 仍选中该密钥），且工具栏图标/title 立即变为该密钥（无需等待下一轮采样）
- [ ] popup 顶栏密钥切换：按钮显示当前 `分组 / 密钥` 且宽度随文本自适应；点击展开候选菜单，点击某项直接切换，一屏只显示选中的那个；点击外部 / Esc 关闭
- [ ] 今日累计折线：Y 轴有数字刻度与「元」（左上方不重叠）、X 轴 0/6/12/18/24 点；鼠标悬停出现虚线 + 点 + 浮层 `HH:MM · 累计消耗 ¥x.xx`
- [ ] 环形仪表：百分比 13px；剩余 ≥50% 绿 / 20–50% 橙 / <20% 红 三档颜色正确
- [ ] 「当日曲线 / 每日统计」切换时 popup 总高度不变（面板固定 196px）；两张 SVG 尺寸一致（300×140）
- [ ] 当日曲线日期导航：`‹ 日期 今天 ›` 整体居中；`‹` 可回看近 30 天，历史日显示 00:00–24:00 曲线；「回到今天」可见且能回今日
- [ ] 每日统计：近 7/14/30 天切换；柱状图悬停显示日期与金额；点击柱子跳到当日曲线对应日期
- [ ] 每日统计不显示今日上限线、标签或悬停上限值
- [ ] 设置页总剩余额度：多分组时页面最上方显示全部分组合计（`总剩余额度 ¥x / ¥y`）；单分组且密钥 > 1 时改在该分组卡片内显示 `分组总剩余额度`；单条密钥时隐藏；采样失败但保留上次成功数据的 key 计入合计并在行内显示「沿用上次成功 剩余 ¥x / ¥y」；已用尽计 0、从未采样不计入
- [ ] 当日曲线今日上限线：仅今天显示；今日上限 =（当前剩余 + 今日已用）÷ 含今天剩余工作日数，同一天内不随继续消费变化；按当天累计消耗算出的 Y 轴上限 ≥ 今日上限时才画蓝色虚线与标签，且不改变 Y 轴上限；当天消耗低（Y 轴上限 < 今日上限）时不显示（Y 轴保持低刻度，曲线不被压扁）；历史回看日不显示；失败/已用尽态不显示
- [ ] 「刷新」按钮（仅图标）：请求中转圈至少完整转一圈（800ms），成功后换 ✓ 图标并禁用 3 秒（期间点击无效），3 秒后恢复刷新图标可再次点击；更新数据与「更新于」时间
- [ ] 主题：跟随浏览器深/浅色自动切换（无需手动按钮），弹窗与图表配色同步变化
- [ ] popup 无圆角、无外层留白与额外边框（宽 360px）
- [ ] 将采样周期改为 5 分钟保存：`chrome.alarms.getAll()` 看到 periodInMinutes=5；改回 10 同样生效
- [ ] 一个 401 失效密钥（非额度用尽）：采样后该 key `latest.ok=false`，popup 显示红色错误条；若它是当前图标展示密钥，工具栏图标显示红环 + `!`（否则不影响工具栏）；其它 key 数据正常
- [ ] 额度已用尽密钥：采样后该 key `latest.ok=true && latest.exhausted=true`；popup 不显示红色错误条，显示橙色提示「该令牌额度已用尽，充值或额度重置后会自动恢复」，环形 0% 红色、剩余 ¥0；顶栏菜单该项带「已用尽」小标签；若为当前图标展示密钥，工具栏图标为暗红环 + `0`（不是 `!`），title 显示「已用尽」
- [ ] 同一天内额度重置（读数回落）：`today = 上次 today + 本次 used` 不回落；该采样点 `reset:true`；曲线有橙色竖虚线 +「额度重置」标签，悬停显示「额度重置」；每日统计该日柱顶橙点、悬停含「含额度重置」
- [ ] 跨天回落（换新令牌/新周期）：新一天 `today = used`，不出现负数
- [ ] 关闭 Chrome 再打开：storage 数据仍在，图标立即按缓存渲染；若距上次采样超过周期，`onStartup` 会立即补采一次
- [ ] 在 popup 顶栏切到另一个密钥：图标/title 立即换成该密钥的，重新打开 popup 仍记住该选择
- [ ] 删除分组/密钥后，相关 latest/history/iconKeyId 清理正确

---

## 12. 边界、限制与不做的事

- **浏览器完全退出后不能定期采样**（Chrome MV3 扩展生命周期限制）：没有后台进程；Chrome 启动时若超周期补采一次；关闭期间的曲线点缺失（直接按已有采样点连线，不插值）。需要关浏览器也继续更新时使用 `tray/` 托盘应用（第 14 节，独立配置、独立采样）。
- 不引入任何远程脚本/CDN（MV3 CSP 禁止远程代码）；图表用手写 SVG。
- 不做网页内嵌卡片 / 不打开网页 / 不起本地服务；展示入口只有工具栏图标 + popup + options。
- 不做自定义字段映射 UI（`custom` 适配器 v1 只留接口）；历史曲线只回看近 30 天（与 history 保留一致），不做跨月/全年视图；每日统计只展示柱状图，不做汇总卡与明细列表；今日上限线仅在当日曲线中按尺度条件显示。
- 独立运行，不读写其它工具的本地数据或配置；不把密钥写到任何日志/网络以外的地方。
- 密钥仅用于请求所属分组的 Base URL；失败时错误消息里若含掩码后的 key，可原样显示（接口自己会打码），但不得拼出完整 secret。
- 429：单次采样失败即记录，不顺延重试风暴。
- 密钥由用户在设置页粘贴，代码、文档与测试中不得出现真实密钥或真实账号数据。

---

## 13. 参考：已有原型与设计决定

- `prototype/popup-history.html` — 新功能定稿：环形 68px + Tab（当日曲线可回看近 30 天，含按尺度条件显示的今日上限线 / 每日统计柱状图）；含额度重置演示（令牌 C）与三档环色演示（令牌 A/B/D）。
- `prototype/popup.html` — 初版定稿：环形 68px + 今日折线；3 个示例 key 可下拉切换（含失败态错误条）。
- `prototype/options.html` — 初版设置页原型。
- `prototype/options-v2.html` — 设置页定稿原型（含总剩余额度：多分组顶部合计 / 单分组组内合计；顶部预览条可切换 2/1 分组 × 多/单密钥）。
- `prototype/toolbar.html` — 工具栏 5 状态与规则。
- `prototype/archive/` — 过程稿（popup 4 变体、旧总览），仅供对照，不要求实现。
- 颜色变量：bg `#15161a`、panel `#24262c`、panel-2 `#2c2f36`、line `#3a3d46`、text `#e8eaee`、muted `#9aa0ab`、green `#34d399`、orange `#f5a524`、red `#f04d4d`、blue `#5aa9ff`。
- 字体：`"Microsoft YaHei UI", "PingFang SC", system-ui, sans-serif`。

---

## 14. Windows 托盘应用（方案 A，`tray/`）

目标：任务栏托盘常驻，**关闭 Chrome 也能更新**；不依赖扩展的 service worker 与 `chrome.storage`，自己保存配置、独立采样；展示与算法口径与扩展保持一致。

### 14.1 工程与运行
- `tray/BloodBarTray.csproj`：C# / .NET 10 WinForms（`net10.0-windows`，`UseWindowsForms`），无第三方依赖。
- 入口 `Program.cs`：单实例 Mutex `BloodBarTray_SingleInstance`（重复启动广播 `BloodBarTray_ShowSettings` 唤起已有实例打开设置页）；全局异常兜底写 `%APPDATA%\BloodBarTray\crash.log`；`--selftest` 无 UI 自检；`--preview out.png <curve|stats|settings|icons|widget-h|widget-v> [light|dark]` 开发用原型截图。
- 数据文件：`%APPDATA%\BloodBarTray\state.json`（结构与第 3 节 state 一致：`settings / groups / latest / history / lastSampleAt`；camelCase、缩进、省略 null）；损坏时备份 `.bad` 后从空白开始；写入用 tmp 后移动覆盖。
- 开机自启：`HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 值 `BloodBarTray`，右键菜单可切换。
- 首次运行（没有分组 / 没有密钥）自动打开设置窗。

### 14.2 采样与算法（与扩展同口径）
- 适配器 `packy`：GET `<baseUrl>/api/usage/token/`，`Authorization: Bearer <secret>`，`Accept: application/json`，15s 超时；`code === true` 时 `used = (total_granted - total_available) / 500000`、`total = total_granted / 500000`；失败 `HTTP <status> <message>`，`exhausted = /额度已用尽|RemainQuota\s*=\s*-/`（其它 401 不算 exhausted）。
- `today` / 重置规则同 5.2；`exhausted` 记为 `ok:true, exhausted:true, remain:0, pct:0`，保留旧 used/total/today 且不追加 history；真正失败 `ok:false` 保留旧字段、不追加 history；history 保留 30 天、按 t 升序去重；裁剪 / 孤儿清理同扩展。
- 定时采样：按 `settings.intervalMin`（5/10/20/30/60/120，默认 10）的 WinForms Timer；启动时若距上次采样超过周期立即补采；「立即刷新」与面板刷新按钮共用串行采样（在途时复用同一个 Task）。
- 采样完成后重读 state.json，只合并在存密钥（防止采样期间配置变更后复活已删密钥）。

### 14.3 托盘图标 / 任务栏组件 / 菜单
- 图标：方案 C 同款自绘圆环（32px GDI+ 绘制后转 Icon，Windows 托盘按需缩放）：深色内盘 `#24262c`、环宽 `0.115×size`、数字字号 0.66 / 0.43（3 位）/ 0.72（`!`）；正常三档 + exhausted 暗红轨道 + `0` + failed 红环 + `!` + unconfigured 灰空环；仅判断当前图标展示密钥（`settings.iconKeyId`）。
- Tooltip：`NotifyIcon.Text`（≤63 字符），文案同扩展 `computeActionState.title`。
- 左键托盘：打开设置页。右键菜单：主题 ▸（跟随系统 / 浅色 / 深色，勾选当前项）/ 设置… / 立即刷新 / 开机自启 / 退出；菜单配色跟随当前主题。
- **任务栏监控组件**（`TaskbarWidget.cs`）：贴在任务栏通知区旁边的指标块，指标 A = 剩余百分比（档位色）+ 今日累计消耗 sparkline（当天 00:00–24:00 映射）；鼠标悬停 150ms 展开完整面板（不抢焦点），光标离开组件与面板约 300ms 后收起；左键组件打开设置页，右键组件弹出托盘菜单。
  - 自适应：横向任务栏（上/下）高度跟随任务栏、宽度按内容随 DPI 自适应（96 DPI 基准 124 逻辑 px）；竖向任务栏（左/右）宽度跟随任务栏厚度（任务栏宽度 - 8）、内容竖排（标签 / 大数字 / 迷你曲线）；统一按逻辑像素绘制并随窗口 DPI 缩放。
  - 定位：查 `Shell_TrayWnd` 与 `TrayNotifyWnd`，横向放在通知区左侧、竖向放在通知区上方；枚举 `Shell_TrayWnd` 的子窗口中其它进程的可见组件窗口（如 Argus 的 `ArgusTaskbarMonitor`）作为障碍，重叠时向上（竖向）/ 向左（横向）顺延让位，其它组件消失后自动回到原位；每秒重算（移动/缩放/DPI 变化、障碍变化都会重新定位）。
  - 配色：跟随 Windows 任务栏深浅（`SystemUsesLightTheme`，与应用主题 `AppsUseLightTheme` 独立）——深色任务栏用深色块（`WidgetBg #2e3138`，悬停 `#3a3e47`）+ 浅色文字，浅色任务栏用浅色块（`#f7f8fa`）+ 深色文字；每秒检查任务栏主题变化自动换色。
  - 外观：窗口设置 8px 圆角 `Region`（圆角外露出任务栏），绘制底与 Region 一致，避免方形底块。
  - Win10：`SetParent` 嵌入 `Shell_TrayWnd`（子窗口，随任务栏显隐，不遮挡全屏应用）；Win11（build ≥ 22000）或嵌入失败：退化为贴靠任务栏的 TopMost 悬浮条。
  - Explorer 重启：监听 `TaskbarCreated` 广播，重建托盘图标与组件。
- 稳定性：所有采样入口统一 `SafeSampleAsync`（异常记 `crash.log`，不让 `async void` 打崩进程）；采样结果经 `Control.BeginInvoke` 切回 UI 线程再改控件；`Storage.Load/Save` 进程内加锁；隐藏面板不做无谓重绘（弹出时重新 `Bind`）；弹出菜单（面板密钥菜单、设置窗下拉）复用同一个 `ContextMenuStrip` 实例，禁止在 `Closed` 回调里同步 `Dispose`（否则菜单项点击的后续处理访问已释放句柄会抛 `ObjectDisposedException`，导致切换密钥失败甚至进程退出）。
- 设置窗字号：正文/输入 14px、卡片标题 13.5px、提示 12.5~13px、密钥列表名称 14.5px / 掩码 12px（窗口 800×792）。

### 14.4 面板（PopupForm）、设置窗（SettingsForm）与主题
- 主题：`settings.theme` = `system`（默认，跟随 `AppsUseLightTheme`）/ `light` / `dark`；`Palette.ThemeSetting` + `Palette.Current()` 统一取色；设置页「主题」分段点击立即生效并持久化，托盘右键「主题 ▸」同步；切换后面板、设置窗、菜单、任务栏组件同时刷新。
- 面板：380px 圆角无边框（Argus 风格：中性深灰底、极淡分隔线、白色主文字 + 灰色次要文字、用色克制）、深 / 浅两套配色。结构自上而下：顶栏（小圆环 + 标题，右侧密钥下拉文本按钮）；hero 区（大号百分比 +「% 剩余」+ 剩余/总额小字，右侧当日累计细 sparkline）；三列指标（剩余 / 已用 / 今日消耗）；红色失败条 / 橙色已用尽条；tab（纯文字 + 选中下划线：当日曲线 / 每日统计）+ 日期导航或 7/14/30 天切换；图表（当日曲线含重置点与今日上限条件线；每日统计柱状图点击跳曲线）；「全部密钥」列表（按当前密钥置顶 + 剩余比例升序，最多 4 行，每行小圆点 + 名称 + 右侧剩余金额 + 余额方向细进度条，可点击切换密钥；其余显示「其余 N 个密钥 合计剩余」）；底栏（设置 / 刷新文本按钮，最小旋转 800ms、成功后 ✓ 禁用 3s / 更新于时间 + 采样周期）。
- 面板由任务栏组件悬停展开（`ShowWithoutActivation`，不抢焦点）；点击面板内控件后正常激活，点击外部（失焦）或 Esc 隐藏；密钥下拉菜单展开时不隐藏。
- 设置窗：自绘无边框圆角窗口 + 自定义标题栏（拖动移动 / 关闭） + 三张卡片分区：通用（采样周期下拉、主题分段、开机自启开关）；分组（分组下拉 + 新增/删除、分组名 / Base URL 输入框、只读适配器 `packy`）；密钥（自绘密钥列表 + 名称 / secret 输入框 + 显示明文 + 新增/删除）。底栏取消 / 保存（校验错误在窗内提示，不弹 MessageBox）；保存前校验（分组名、URL、密钥名、secret 非空），清理孤儿、修正失效 `iconKeyId`，保存后立即采样一次。供主程序调用 `ApplyTheme()` / `SyncTheme(theme)`。

### 14.5 验收（托盘）
- [ ] `dotnet build tray/BloodBarTray.csproj -c Release` 0 警告 0 错误；`BloodBarTray.exe --selftest` 全部通过
- [ ] 首次运行打开设置窗；保存分组 + 密钥后托盘出现圆环图标，采样成功显示数字与 tooltip
- [ ] 任务栏出现监控组件（横向/竖向停靠均自适应），悬停展开面板、移出收起；右键组件弹菜单；左键组件/托盘打开设置页
- [ ] 托盘右键菜单：主题（跟随系统/浅色/深色）、设置、立即刷新、开机自启、退出
- [ ] 设置窗主题分段点击立即切换深浅色，面板/菜单/任务栏组件同步变色；设置窗自绘控件无原生灰色控件
- [ ] 关闭 Chrome 后托盘仍按采样周期更新；Explorer 重启后图标与组件自动恢复
- [ ] 采样失败 / 已用尽 / 未配置 / 额度重置 / 跨天回落 / 今日上限线 行为与扩展一致
