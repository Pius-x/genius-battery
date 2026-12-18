# 天才电量（genius-battery）

Chrome 扩展（Manifest V3）：在浏览器工具栏用「电池」图标显示 API 额度余量，点击弹出小窗查看当前密钥详情、当日消耗曲线（可回看近 30 天）与每日统计（含预期日耗参考线）。支持多个 baseUrl 分组、每组多个密钥、可选采样周期。

> 状态：**设计定稿，已实现**。唯一事实源是 [`docs/SPEC.md`](docs/SPEC.md)，视觉原型在 `prototype/`。

## 定稿信息

| 项 | 值 |
|---|---|
| 显示名（扩展 name / 界面标题） | **天才电量** |
| 项目名 / 仓库名 | `genius-battery`（目录 `D:\Project\github\genius-battery`） |
| 类型 | Chrome MV3 扩展，纯原生 HTML/CSS/JS，无构建、无依赖、无远程脚本 |
| 采样周期选项 | 5 / **10（默认）** / 20 / 30 / 60 / 120 分钟（全局一个设置） |
| 首个适配器 | `packy`（Packy 用量接口）；架构预留其它 baseUrl / 适配器 |
| 展示入口 | 工具栏图标（电池 + badge 剩余百分比 + hover 文本）→ 点击弹出 popup 小窗；**不打开网页、不起本地服务** |

## 功能要点

1. **多分组**：一个分组 = 一个 Base URL（+ 适配器），可增删；同一 Base URL 下支持添加多个密钥。
2. **采样周期**：5 / 10 / 20 / 30 / 60 / 120 分钟，默认 10 分钟。
3. **工具栏图标**：电池形状，填充比例 = 「图标展示」勾选的密钥之剩余 / 总额；badge 显示剩余百分比；hover 显示「天才电量 · 分组/密钥 · 剩余 ¥x / ¥y（z%）」。
4. **设置页**：每个密钥行有「图标展示」单选（全局只能选一个），决定工具栏图标展示哪个密钥。
5. **Popup 小窗**：
   - 顶栏密钥切换（按钮宽度随文本自适应，点击展开菜单直接切换，一屏只展示选中的密钥）+ 环形仪表（68px，百分比 13px，三档颜色：≥50% 绿 / 20–50% 橙 / <20% 红）+ 右侧三行数据 + 错误条；弹窗宽 360px。
   - **当日曲线** tab：日期导航 `‹ 12-18 今天 ›` 居中（可回看近 30 天，右侧「回到今天」）；Y 轴刻度 + hover 浮层；额度重置点用橙色竖虚线 + 空心点 +「额度重置」标出。
   - **每日统计** tab：近 7 / 14 / 30 天柱状图（悬停看值、点击柱子跳到当日曲线）；蓝色虚线为**预期日耗** = 当前剩余额度 ÷ 当月剩余工作日数（周一至周五）。
   - 两个 tab 面板等高（192px），切换时弹窗不跳动；右上刷新按钮；底栏设置入口。
6. **额度重置处理**：同一天内读数回落视为额度重置，当日累计消耗继续累加（`today = 上次 today + 本次 used`），采样点带 `reset: true`，曲线与柱状图都有重置标记。
7. **通用化**：通过适配器层支持其它 baseUrl 分组（v1 先实现 `packy` 适配器）。
8. **不打开网页**：全部通过工具栏图标 + popup 完成；iTab 无法内嵌自定义卡片，已确认走扩展路线。

## 目录结构

```
.
├── README.md                 本文件
├── docs/
│   └── SPEC.md               完整实现规格（数据模型、适配器、采样规则、UI 规格、验收清单）
├── manifest.json             扩展清单（MV3）
├── background.js             service worker（alarm、采样、消息）
├── src/
│   ├── storage.js            默认值 / 读写 / history 裁剪 / 掩码
│   ├── format.js             金额、刻度、时间格式化
│   ├── stats.js              工作日与预期日耗计算
│   ├── adapters.js           packy 适配器 + registry
│   ├── sample.js             今日消耗与重置算法、采样记录
│   └── action-icon.js        工具栏电池图标 / badge / title
├── popup/                    popup.html / popup.css / popup.js
├── options/                  options.html / options.css / options.js
├── icons/                    icon16/32/48/128.png
├── scripts/gen-icons.mjs     生成图标 PNG（node scripts/gen-icons.mjs）
├── tests/                    Node 单测（node --test tests/）
└── prototype/
    ├── popup-history.html    新功能定稿原型（当日曲线回看 + 每日统计 + 额度重置 + 预期线）
    ├── popup.html            初版 Popup 原型
    ├── options.html          定稿设置页原型
    ├── toolbar.html          工具栏电池图标 5 种状态 + hover 文本规则
    └── archive/              过程稿
```

## 安装与自测

1. 打开 `chrome://extensions`，开启「开发者模式」。
2. 点「加载已解压的扩展程序」，选择仓库根目录（`D:\Project\github\genius-battery`）。
3. 打开设置页，添加分组（如 Base URL `https://www.packyapi.net`、适配器 `packy`）与密钥，勾选「图标展示」并保存，按提示授权域名。
4. 在仓库根目录运行 `node --test` 执行全部单元测试（覆盖 today/重置算法、适配器解析、裁剪、预期日耗、background 流程等）。

## 关键限制

- **浏览器完全退出后扩展无法采样**（MV3 生命周期）；Chrome 启动时若已超过采样周期会立即补采一次。
- 预期日耗按自然月工作日（周一至周五，不含法定节假日/调休）计算。
- 不修改现有 `packy-usage` skill 与 `~/.zcode/workspace/default/packy-readings.json`；两套东西互不相干。
