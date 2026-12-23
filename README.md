# Genius Battery（genius-battery）

Chrome 扩展（Manifest V3）：在浏览器工具栏用「圆环进度」图标显示 API 额度余量，点击弹出小窗查看当前密钥详情、当日消耗曲线（可回看近 30 天，含按尺度条件显示的今日上限参考线）与每日统计。支持多个 baseUrl 分组、每组多个密钥、可选采样周期。

另附带一个独立的 **Windows 托盘应用**（`tray/`，C# / .NET Framework 4.8 WinForms，Windows 10 1903+ / Windows 11 自带、无需安装运行时）：任务栏托盘图标 + 同款弹窗，自己保存配置、独立采样，**关闭 Chrome 也能持续更新**。

> 状态：**设计定稿，已实现**。唯一事实源是 [`docs/SPEC.md`](docs/SPEC.md)，视觉原型在 `prototype/`。

## 界面预览

> 以下截图均使用**演示数据**，不是真实密钥或余额。托盘截图由 `--preview` 用实际界面渲染导出，扩展截图为实际 popup / 设置页。

### 浏览器扩展

| Popup · 深色 | Popup · 浅色 |
|---|---|
| ![扩展 Popup 深色](docs/screenshots/ext-popup-dark.png) | ![扩展 Popup 浅色](docs/screenshots/ext-popup-light.png) |

![扩展设置页 · 深色](docs/screenshots/ext-options-dark.png)

### Windows 托盘应用

| 大面板 · 深色 | 大面板 · 浅色 |
|---|---|
| ![托盘大面板深色](docs/screenshots/tray-dashboard-dark.png) | ![托盘大面板浅色](docs/screenshots/tray-dashboard-light.png) |

| 大面板 · 密钥浮窗（点右缘总剩余进度条展开） | 设置页 · 深色 |
|---|---|
| ![托盘密钥浮窗](docs/screenshots/tray-dashboard-flyout-dark.png) | ![托盘设置页](docs/screenshots/tray-settings-dark.png) |

小面板（悬停任务栏组件展开，深色）：

![托盘小面板](docs/screenshots/tray-popup-dark.png)

任务栏组件曲线（10 组虚拟数据：左侧竖向 120×68 / 右侧横向 K1 约 129×40，窗口含四周 4px 透明边距）：

![任务栏组件虚拟数据](docs/screenshots/tray-widgets-dark.png)

应用图标（方案 A：青绿渐变 + 电池波形；扩展 / 安装器 / 快捷方式 / exe 与任务栏按钮 / 大面板 / 设置窗 / 托盘「应用图标」共用同一套）：

![应用图标资产](docs/screenshots/icon-set.png)

## 定稿信息

| 项 | 值 |
|---|---|
| 显示名（扩展 name / 界面标题） | **Genius Battery** |
| 项目名 / 仓库名 | `genius-battery` |
| 类型 | Chrome MV3 扩展，纯原生 HTML/CSS/JS，无构建、无依赖、无远程脚本；外加 `tray/` Windows 托盘应用（C# WinForms，独立运行） |
| 采样周期选项 | 5 / **10（默认）** / 20 / 30 / 60 / 120 分钟（全局一个设置） |
| 首个适配器 | `packy`（Packy 用量接口）；架构预留其它 baseUrl / 适配器 |
| 展示入口 | 工具栏图标（圆环进度 + 中心百分比 + hover 文本）→ 点击弹出 popup 小窗；**不打开网页、不起本地服务** |

## 功能要点

1. **多分组**：一个分组 = 一个 Base URL（+ 适配器），可增删；同一 Base URL 下支持添加多个密钥。
2. **采样周期**：5 / 10 / 20 / 30 / 60 / 120 分钟，默认 10 分钟。
3. **工具栏图标**：细圆环进度 + 中心大号自绘百分比数字（不使用 Chrome badge；按 16/32/48px 原生绘制、深色内盘，环贴满整个图标），颜色按剩余档位：≥50% 绿 / 20–50% 橙 / <20% 红；hover 显示「Genius Battery · 分组/密钥 · 剩余 ¥x / ¥y（z%）」。采样失败（仅当前图标展示密钥）显示红环 + `!`；未配置显示灰色空环。
4. **设置页**：增删分组/多密钥、采样周期、密钥掩码与复制按钮；工具栏图标展示哪个密钥由 popup 顶栏最后选择的密钥决定（记住选择）。每个密钥行有余额进度条；**总剩余额度进度条**（全部密钥 > 1 时显示）：多分组在页面最上方显示全部分组合计，单分组在该分组卡片内显示本分组合计；有上次成功数据的密钥都计入（采样失败沿用上次成功的也计入，已用尽计 0，从未采样不计入）。
5. **Popup 小窗**：
   - 顶栏：密钥切换（按钮宽度随文本自适应，点击展开菜单直接切换，一屏只展示选中的密钥）+ 图标式刷新按钮（请求中转圈至少完整一圈 800ms，成功后变 ✓ 并禁用 3 秒）；环形仪表（68px，百分比 13px，三档颜色：≥50% 绿 / 20–50% 橙 / <20% 红）+ 右侧三行数据 + 错误条；宽 360px，无圆角、无外层边框。
   - **主题**：跟随浏览器 `prefers-color-scheme` 自动切换深/浅色两套配色；SVG 图表颜色同步跟随。
   - **当日曲线** tab：日期导航 `‹ 12-18 今天 ›` 居中（可回看近 30 天，右侧「回到今天」）；Y 轴刻度 + hover 浮层；额度重置点用橙色竖虚线 + 空心点 +「额度重置」标出；今天在 Y 轴尺度已覆盖**今日上限**（滚动版：`(当前剩余 + 今日已用) ÷ 含今天剩余工作日数`，同一天内固定）时显示蓝色虚线参考线 + 标签（低消耗时不画，也不拉大 Y 轴；历史日不显示）。
   - **每日统计** tab：近 7 / 14 / 30 天柱状图（悬停看值、点击柱子跳到当日曲线），不显示今日上限线。
   - 两个 tab 面板等高（196px），切换时弹窗不跳动；底栏设置入口为仅齿轮图标按钮（28×28，无文字，底栏高 34px）。
   - **配色**：与托盘版统一（`prototype/tray-v3.html` 提亮深色 / 浅色两套）；刷新图标、设置齿轮、眼睛等线性图标与托盘 v4 同款；图表 Y 轴刻度带 `¥`（不再单独画「元」），左边距收窄。
6. **额度重置处理**：同一天内读数回落视为额度重置，当日累计消耗继续累加（`today = 上次 today + 本次 used`），采样点带 `reset: true`，曲线与柱状图都有重置标记。
6.1 **额度已用尽（exhausted，正常状态）**：令牌额度用完（401 且消息含「额度已用尽」）不按采样失败处理——记为 `ok:true + exhausted:true`（剩余 0、保留上次已用/今日数据）；popup 显示橙色中性提示「该令牌额度已用尽，充值或额度重置后会自动恢复」、0% 红环；顶栏菜单该项带「已用尽」标签；工具栏图标为暗红环 + `0`（不是 `!`）；充值或重置后下次采样自动恢复。
6.2 **采样的真正失败**：网络超时 / 5xx / 其它 401 等仍按失败处理——popup 红色错误条，当前图标展示密钥失败时工具栏图标显示红环 + `!`。
7. **通用化**：通过适配器层支持其它 baseUrl 分组（v1 先实现 `packy` 适配器）。
8. **不打开网页**：全部通过工具栏图标 + popup 完成，不依赖网页内嵌卡片或本地服务。

## 目录结构

```
.
├── README.md                 本文件
├── docs/
│   ├── SPEC.md               完整实现规格（数据模型、适配器、采样规则、UI 规格、验收清单）
│   └── screenshots/          README 用截图（演示数据）
├── extension/                Chrome MV3 扩展（chrome://extensions 加载这一层目录）
│   ├── manifest.json         扩展清单（MV3）
│   ├── background.js         service worker（alarm、采样、消息）
│   ├── src/
│   │   ├── storage.js        默认值 / 读写 / history 裁剪 / 掩码
│   │   ├── format.js         金额、刻度、时间格式化
│   │   ├── stats.js          含今天剩余工作日与今日上限计算
│   │   ├── adapters.js       packy 适配器 + registry
│   │   ├── sample.js         今日消耗与重置算法、采样记录
│   │   └── action-icon.js    工具栏圆环图标 / title
│   ├── popup/                popup.html / popup.css / popup.js
│   ├── options/              options.html / options.css / options.js
│   ├── icons/                icon16/32/48/128.png（应用图标；由 scripts/gen_icons.py 从矢量几何生成，托盘 / 窗口 / 安装器共用同一套）
│   └── tests/                Node 单测（仓库根目录 node --test）
├── tray/                     Windows 托盘应用（C# / .NET Framework 4.8 WinForms，方案 A 独立采样）
│   ├── BloodBarTray.csproj   net48；引用 System.Text.Json 8.0.5（NuGet）
│   ├── app.config            PerMonitorV2 DPI 声明 + 绑定重定向（net48 没有 Application.SetHighDpiMode）
│   ├── Compat.cs             net48 缺失 API 的最小 polyfill（Math.Clamp / Index / 文本测量 / 文件替换）
│   ├── Program.cs            入口（--selftest 自检 / --preview 原型截图）
│   ├── Models.cs  Storage.cs 数据模型与 %APPDATA%\BloodBarTray\state.json 读写
│   ├── Logic.cs              适配器、采样、今日消耗/重置/今日上限算法（镜像扩展口径）
│   ├── IconPainter.cs        托盘图标（应用图标 / 环形剩余百分比，GDI+ 自绘）
│   ├── Theme.cs  Startup.cs  深浅配色（跟随系统）/ 开机自启（HKCU Run）
│   ├── UiControls.cs         自绘图表（¥ 刻度 / DPI 缩放）、窗口边框（方案 A）、菜单渲染
│   ├── UiIcons.cs            线性图标（刷新 / 关闭 / 齿轮 / 对勾，三窗统一）
│   ├── DashboardForm.cs      大面板（逻辑 900×700，主体全宽 + 右缘总剩余进度条 / 密钥浮窗）
│   ├── WindowCorners.cs      窗口四角抗锯齿覆盖层 + 内缩角 Region
│   ├── WindowAnimator.cs     弹窗淡入淡出 / 滑动动画
│   ├── PopupForm.cs          托盘弹出的面板（逻辑 420×464，DPI 缩放）
│   ├── SettingsForm.cs       设置窗（采样周期 / 主题 / 托盘图标 / 组件样式 / 开机自启 / 分组 / 多密钥）
│   ├── TaskbarWidget.cs      任务栏监控组件（竖 / 横自适应、避让其它组件）
│   ├── TrayContext.cs        托盘图标、菜单、定时采样
│   ├── SelfTest.cs           无 UI 自检
│   ├── Preview.cs            开发用原型截图（--preview）
│   └── installer/icon.ico    安装器 / 快捷方式 / 卸载项图标
├── scripts/
│   ├── gen_icons.py          应用图标矢量几何生成器（输出扩展 PNG / 托盘 ico / icon.svg）
│   ├── icon.svg              应用图标基准矢量源（1000×1000，基准图几何重建）
│   ├── pack_extension.py     打包扩展 zip（--version 注入版本号，默认取 manifest 版本）
│   ├── check_tag_version.py  校验发布 tag 格式（vX.Y.Z）与递增
│   ├── installer.nsi         NSIS 安装包脚本（per-machine、默认 C:\Program Files\BloodBarTray、卸载可选删用户数据）
│   └── build_installer.ps1   一条命令构建托盘 + 生成 dist\BloodBarTray-v<version>-setup.exe
├── .github/workflows/
│   ├── ci.yml                push main / PR：扩展单测 + 托盘构建自检
│   └── build-release.yml     push v* tag：校验 tag → 构建 → GitHub Release
└── prototype/                视觉定稿原型（扩展与托盘共用）
    ├── popup-history.html    新功能定稿原型（当日曲线回看含条件性今日上限线 + 每日统计 + 额度重置）
    ├── popup.html            初版 Popup 原型
    ├── options.html          定稿设置页原型
    ├── toolbar.html          初版工具栏电池图标 5 种状态 + hover 文本规则
    ├── toolbar-icons.html    工具栏图标重设计方案（方案 C 定稿：圆环 + 自绘数字）
    ├── tray-v3.html          托盘 v3 原型（大面板 / 任务栏组件 / 小面板 / 设置页 / 主题配色）
    ├── tray-v4.html          托盘 v4 原型（小面板修复 / 图表 Y 轴 / 字号与 DPI / 托盘图标 / 密钥浮窗 / 圆角方案 A）
    ├── tray-v5.html          托盘 v5 原型（右缘半边按钮 + 任务栏曲线最近 N 小时滑窗）
    ├── tray-v6.html          托盘 v6 原型（右缘「总剩余」半边进度条 + 线性 chevron 左拉符号；滑窗默认 4 小时）
    ├── tray-v7.html ~ tray-v16.html  任务栏组件曲线与自适应方案探索（v10：Y 轴自适应；v11~v15：竖向方案 / 文字样式 / 降级 / 自适应；v16：K1 横向紧凑 / V2 竖向窄宽度 / 图标候选，最新）
    ├── extension-v4.html     扩展 v4 原型（同步托盘配色与图标）
    └── archive/              过程稿
```

## 安装与自测

1. 打开 `chrome://extensions`，开启「开发者模式」。
2. 点「加载已解压的扩展程序」，选择 `extension/` 目录（包含 `manifest.json` 的那一层目录）。
3. 打开设置页，添加分组（如 Base URL `https://www.packyapi.net`、适配器 `packy`）与密钥并保存，按提示授权域名；在 popup 顶栏选择要展示的密钥即可。
4. 在仓库根目录运行 `node --test` 执行全部单元测试（覆盖 today/重置算法、适配器解析、裁剪、今日上限、background 流程等；也可 `cd extension && node --test`）。

> 目录调整说明：早期版本把扩展文件直接放在仓库根目录。若浏览器里已按旧路径加载过扩展，移除旧条目后重新加载 `extension/` 即可；未打包扩展的 ID 由加载目录决定，换了目录后 `chrome.storage.local` 里的旧配置不会自动带过去，需要在设置页重新填一次分组与密钥（历史曲线从新目录重新积累）。

### 打包分发（zip）

将 `extension/` 下的运行时文件（`manifest.json`、`background.js`、`src/`、`popup/`、`options/`、`icons/`，不含开发用的 `tests/`、`scripts/`）压缩为 zip，**`manifest.json` 位于 zip 根目录**。用途：

- 上传 Chrome Web Store；
- 发给别人：解压后「加载已解压的扩展程序」选择解压目录。

产物放在 `dist/genius-battery-extension-v<version>.zip`（已 gitignore，不提交）。本地打包可运行 `python scripts/pack_extension.py --version <version>`（不传 `--version` 时用 `manifest.json` 当前版本）。

### GitHub Actions 构建与 Release（tag 驱动）

两个 workflow：

- `.github/workflows/ci.yml`：push 到 `main` / Pull Request 时跑扩展单测（`node --test`）和托盘构建 + `--selftest`，不产出 Release。
- `.github/workflows/build-release.yml`：**只在推送 `v*` tag 时运行**（`ci.yml` 之外的构建/发布以 tag 为唯一触发条件）：
  1. `validate-tag`：校验 tag 必须为 `vMAJOR.MINOR.PATCH`（如 `v0.3.0`，不接受 `v0.3` / 预发布后缀），且必须**严格大于仓库已有全部版本 tag**（单调递增）；不合法直接失败。
  2. `test-extension` / `build-extension` / `build-tray`：**版本号以 tag 为准**（tag 去掉 `v`）——自动注入 zip 内 `manifest.json` 的 `version`，并通过 `-Version` 传给 NSIS 写入安装包与「应用和功能」；**不需要在代码里改版本号**（仓库内 `manifest.json` / `.csproj` 的版本字段只是本地开发默认值）。`build-tray` 在 windows-latest 上安装 NSIS、构建 net48、跑 `--selftest`、调用 `scripts/build_installer.ps1` 生成安装包。
  3. `release`：创建 GitHub Release，附件：
     - `genius-battery-extension-v<version>.zip`（Chrome 扩展）
     - `BloodBarTray-v<version>-setup.exe`（Windows 托盘应用 NSIS 安装包，约 500 KB，免运行时）

发布新版本只需打 tag 并推送（tag 必须递增）：

```bash
git tag v0.3.0
git push origin v0.3.0
```

## Windows 托盘应用（`tray/`）

方案 A：托盘独立运行——自己存配置、独立采样，**不依赖 Chrome，浏览器关着也能更新**。算法与展示口径与扩展一致（今日消耗/额度重置/今日上限滚动算法、圆环图标配色、余额进度条、已用尽/失败处理）。

### 下载与安装

从 [Releases](https://github.com/Pius-x/genius-battery/releases) 下载（托盘仅支持 **Windows 10 1903+ / Windows 11 x64**）：

| 产物 | 说明 |
|---|---|
| `BloodBarTray-v<version>-setup.exe` | **Windows 托盘应用安装包**（约 500 KB）。系统自带 .NET Framework 4.8，**无需安装任何运行时** |
| `genius-battery-extension-v<version>.zip` | **Chrome 扩展**（解压后「加载已解压的扩展程序」） |

**Windows 托盘应用（setup 安装版）**

1. 双击 `BloodBarTray-v<version>-setup.exe`（需要管理员权限 / UAC）。
2. 安装向导只有三步：选择安装目录（默认 `C:\Program Files\BloodBarTray`，可自选）→ 正在安装 → 完成（无欢迎页、无组件页）；会自动创建开始菜单「Genius Battery → Genius Battery / 卸载 Genius Battery」与桌面快捷方式「Genius Battery」（旧版中文命名的快捷方式会在覆盖安装 / 卸载时自动清理）。
3. 安装完成页可勾选「立即运行 Genius Battery」；启动时直接显示大面板，若还没有填写任何密钥（Secret）会再弹出设置页并聚焦 Secret，粘贴 Secret 保存即可开始采样；设置页取消 / 保存 / 关闭后都回到大面板。
4. 启动后常驻**系统托盘**（不一定有窗口，看右下角托盘图标）；左键托盘图标打开大面板，右键菜单可「主题 / 设置… / 立即刷新 / 开机自启 / 退出」；关闭窗口不会退出进程，退出请用托盘右键「退出」。
5. 覆盖升级：安装前请先在托盘右键「退出」（安装器检测到程序在运行会提示先关闭）；已开启的「开机自启」会自动改指向新安装路径。
6. 卸载：Windows 设置 → 应用 → 已安装的应用 → Genius Battery（或开始菜单「卸载 Genius Battery」）。卸载最后一步可选择**同时删除用户数据**（`%APPDATA%\BloodBarTray`，默认不勾选、保留配置和密钥）。

- 数据位置：`%APPDATA%\BloodBarTray\state.json`（与安装目录无关）；开机自启：`HKCU\Software\Microsoft\Windows\CurrentVersion\Run\BloodBarTray`，值为安装目录下的 exe 路径（移动安装目录后需重新勾选）。

**Chrome 扩展**

解压 `genius-battery-extension-v<version>.zip` 到任意目录 → 打开 `chrome://extensions` 开启「开发者模式」→「加载已解压的扩展程序」选择解压目录（含 `manifest.json` 的那一层）。

- **任务栏监控组件**（Argus 风格，定稿对齐 `prototype/tray-v16.html`）：贴在 Windows 任务栏通知区旁边的指标块，**窗口铺满任务栏厚度**（横向任务栏 = 任务栏高度，竖向任务栏 = 任务栏宽度），可见底板在窗内四周各留 4 逻辑像素、圆角、**半透明**（深色任务栏叠 6% 白 / 浅色任务栏叠 5% 黑，悬停提亮），与任务栏底色融为一体。**文字样式 D**：无标签，只保留 **63%**（档位色粗体）与今日消耗 **+¥xx**（白色粗体，支持 4 位以上金额，不裁不换行）。**横向 K1 紧凑**：底板高 = 任务栏高 − 8，`k = clamp(底板高/32, .7, 1.4)`；底板宽按内容算 = 左 7k + 文字宽 + 3k + **固定曲线 36k** + 右 5k（标准约 121×32 / 窗口约 129×40；关掉某项只收缩底板、曲线保持 36k 不变宽；无曲线时底板 = 7k + 文字宽 + 5k；仅曲线 48k）；63% 14.5k + 3k 间距 + 今日 10.5k 基线对齐靠左，曲线右对齐、高 = 宽 ÷ 2.14、贴底 2k。**竖向方案 C + V2**：底板宽 = 任务栏宽 − 8，底板高 = `clamp(底板宽×0.54, 46, 60)`，63% = `clamp(底板宽×0.147, 12.5, 16.5)` 左上 (8, 5)、今日 = `clamp(底板宽×0.103, 9, 11.5)` 右下（右 8 / 底 5，4 位金额超宽继续缩到 ≥8px），窄宽度不再等比缩到看不清；曲线作底板背景（宽 = 底板宽 − 16，2.14:1，55% 不透明度，贴底 2）**底板宽 ≥ 88 保留、< 88 去曲线**（仍显示 63% + 今日消耗）。**内容开关**（设置页「通用 → 组件样式」）：**剩余百分比 / 今日消耗 / 曲线展示** 三项独立开关（`settings.widgetPct / widgetToday / widgetCurve`，默认全开），任一项开 = 显示组件，**三项全关 = 关闭任务栏组件**（旧 `showWidget:false` 自动迁移为三项全关）。曲线为 2px 线 + 极淡渐变，只取**最近 4 小时内的当天数据**（窗口起点 = `max(now − 4h, 当天 00:00)`，零点后从 0 重新开始、不与昨天连线），点按自身时间范围铺满曲线区（单点居中）；**Y 轴自适应（不从 0 开始）**：按窗口内 min–max 上下各留 10%，曲线居中占约 83% 高度、最高点不贴顶，窗口内出现更高点时等比缩小；平线 / 单点画 50% 高度，无数据只画基线。**嵌入任务栏时压缩任务按钮区（`MSTaskSwWClass`）为自己让位**（真正占位，不是浮在上面；退出 / 关闭组件 / Explorer 重启时恢复；每秒复查）。**避让任务栏上的其它第三方组件**（如 Argus 的 CPU/内存块）：检测任务栏子窗口中其它进程的组件，重叠时自动沿任务栏方向顺延让位。**方向 / 宽高自适应**：每秒读 `Shell_TrayWnd` 矩形与 DPI，横向 ↔ 竖向切换时自动套用对应模板并重算尺寸 / 圆角 / 字号，任务栏高度或宽度变化时按公式缩放。**应用图标**：全链路统一为「青绿渐变 + 电池波形」图标（`extension/icons/icon16/32/48/128.png` + `tray/installer/icon.ico`，exe `ApplicationIcon` / 大面板 / 设置窗 / 托盘「应用图标」/ 安装器 / 快捷方式 / 扩展共用同一套），不再出现 WinForms 默认图标。图标按基准图重建为**矢量几何**（`scripts/icon.svg`，`scripts/gen_icons.py` 从同一份几何参数超采样 + 面积平均抗锯齿栅格化全部 PNG 与 ICO 帧，边缘干净无振铃 / 雾边）；ICO 共 11 帧（16/20/24/30/32/36/40/48/64/128/256，覆盖 100%–200% DPI 的任务栏按钮与托盘尺寸，托盘 / 窗口 / 设置页预览都按目标像素取帧、不再由系统缩放）；**小尺寸光学补偿**：16–48px 线宽按分级表加粗（16px 外框 1.2 / 波形 1.0 / 圆点 1.5，24px 1.7 / 1.28 / 2.0，30px 1.85 / 1.36 / 2.2，48px 1.94 / 1.38 / 2.43；64px 起按比例），不随尺寸等比变细，形状与大尺寸完全一致。**鼠标悬停**展开小面板（淡入 + 上滑 160ms），移出淡出收起（110ms）；**点击组件打开大面板**（淡入 + 上滑 190ms）；右键组件弹菜单。配色跟随 **Windows 任务栏深浅**（`SystemUsesLightTheme`）。Win10 直接 `SetParent` 嵌入 `Shell_TrayWnd`；Win11 等无法嵌入时退化为贴靠任务栏的 TopMost 悬浮条。
- **大面板**（逻辑 900×700，按 DPI 缩放；点击任务栏组件打开）：顶栏（小圆环 + 「Genius Battery」+ 关闭，**不再放密钥切换下拉框**）；主体全宽：余额卡片（128px 圆环图 + 密钥名 + 剩余金额 + 4 项指标：剩余 / 已用 / 今日消耗 / 今日上限，右上角刷新按钮）+ 图表卡片（当日曲线 / 每日统计 + 日期导航或 7/14/30 天 + 图表铺满 + 汇总行）；多密钥时**右边缘中部**显示「总剩余」**半边竖向进度条**（22×120、左圆角 11；填充高度 = 全部密钥总剩余 / 总额、档位色渐变 + 顶部亮线；**无文字数字**，左侧居中线性 chevron 左拉符号；悬停加宽到 28 并浮出「全部密钥 · 总剩余 ¥x / ¥y 元（z%）」提示；单密钥不显示；浮窗展开时隐藏）——点击从右侧**滑入密钥浮窗**（宽 288，**右侧贴齐面板内边缘**、左侧两角圆角 / 右侧直边，1px 与卡片同款细线边框 `Line`，圆点 + 名称 + 剩余金额 + 余额进度条，点击切换并收起；点外部 / Esc 收起；26px 滑入 + EaseOutQuart，200ms 展开 / 130ms 收起）；底栏 48px 设置齿轮图标（仅图标 30px）+ 更新时间。**窗口圆角抗锯齿**：Region 四角圆弧内缩 1.5px，四角各叠一个点击穿透的分层小窗按同一套边框 / 面板逐像素 alpha 重绘（`WindowCorners`），消除 Win10 Region 硬裁剪的圆角阶梯。**任务栏按钮再次点击收起 / 再点还原**（`WS_MINIMIZEBOX`）。大面板 / 小面板 / 设置窗弹出均有淡入 + 轻微上滑动画（`WindowAnimator`）。
- **小面板**（逻辑 420×464，按 DPI 缩放；悬停任务栏组件展开，淡入 + 上滑 160ms / 淡出 110ms）：与大面板同款结构但更紧凑——顶栏（小圆环 + 标题 + 关闭）；余额卡片（88px 圆环图 + 剩余 + 2×2 指标 + 右上角刷新）；图表卡片（tab + 日期/区间 + 图表，**无底部汇总行**；历史日期时「今天」按钮与 tab 不重叠）；底栏 34px 设置齿轮图标（26px）+ 更新时间；**不展示「全部密钥」列表**（在大面板里切换）。
- **图表**（大小面板共用）：Y 轴刻度带 `¥` 单位（不再单独画「元」），左边距收窄、绘图区更大；X 轴 0 点左对齐绘图区起点（不再与 Y 轴 ¥0 刻度重叠）、24 点右对齐绘图区右缘（不再被截断）、中间刻度居中；每日统计首尾日期钳制在绘图区内；单点数据只画点不画线（修复 1 个采样点时红叉空白）；数据按当天 00:00–24:00 映射。**修复完成后所有图表 hover / 点击柱子 / 重置点 / 今日上限线行为不变**。
- **托盘图标**：设置页「通用 → 托盘图标」可选：**应用图标**（默认，青绿渐变 + 电池波形，与 exe / 窗口 / 安装器 / 扩展同一图标）或**环形剩余百分比**（与浏览器扩展工具栏图标同款画法：圆环 + 内盘数字 + 档位色，失败 `!`、用尽 `0`）；悬停 tooltip 仍显示「Genius Battery · 分组/密钥 · 剩余 ¥x / ¥y（z%）」。
- **字体与清晰度**：大面板 / 小面板全部逻辑坐标 × DPI 缩放，字号整体上调一档（正文 12–13px、指标 16.5–18px、大数 23–24px）；图表刻度 10.5–11.5px。
- **窗口边框**：三窗统一方案 A（整窗铺 1px 边框色 + 内缩 1px 圆角面板），圆角处描边连续无割裂。
- **首次安装**：预置默认分组（packy / `https://www.packyapi.net`）+ 空密钥「主账号」+ 采样周期 10 分钟 / 主题默认深色 / 组件样式三项默认开启 / 托盘图标应用图标；启动时显示大面板，没有 Secret 时自动叠加设置页并聚焦 Secret，粘贴并保存即可开始采样（设置页取消 / 保存 / 关闭后都回到大面板）。
- **左键点击托盘**：打开大面板（与点击任务栏组件一致）。
- **右键菜单**：主题 ▸（跟随系统 / 浅色 / 深色）/ 设置… / 立即刷新 / 开机自启（写 `HKCU\...\Run`）/ 退出。
- **设置窗**：自绘无边框圆角窗口（800×897，方案 A 窗口边框 + 四角抗锯齿覆盖层，弹出淡入 + 上滑 190ms）+ 三张卡片分区（通用 5 行：采样周期 / 主题 / **托盘图标**（应用图标 / 环形百分比，各带 16px 图标）/ **组件样式**（「剩余百分比」「今日消耗」「曲线展示」三个复选方块，默认全选；全部取消即关闭任务栏组件，提示变橙）/ 开机自启；分组：分组名、Base URL、只读适配器；密钥：列表（每行红色回收站图标删除）+ 标题行「＋ 添加密钥」+ 密钥名称一行（半宽）、Secret 一行（输入框内眼睛图标切换明文）、复制），取消 / 保存。
- **主题与配色**：`settings.theme` = `dark`（默认）/ `light` / `system`（跟随 Windows 应用主题），设置页与托盘右键菜单均可切换，即时生效并持久化。暗色主题为提亮一档的中性深灰（面板 `#26282e` / 卡片 `#202227` / 控件 `#30333a`），窗口带 1px 亮边框避免与其它深色窗口混在一起；浏览器扩展也同步这套配色。
- **稳定性**：全局异常兜底写 `%APPDATA%\BloodBarTray\crash.log`；采样结果统一切回 UI 线程；`state.json` 读写加锁；下拉/密钥菜单复用同一 `ContextMenuStrip`（不在 Closed 回调里同步 Dispose，避免 `ObjectDisposedException` 导致切换密钥失败或进程退出）；Explorer 重启（`TaskbarCreated`）自动重建托盘图标与任务栏组件；重复启动会唤起已有实例的设置页。
- **数据位置**：`%APPDATA%\BloodBarTray\state.json`（结构与扩展 state 一致；文件损坏时备份为 `.bad` 后从空白开始）。
- **单实例**：重复启动不新开进程，打开已有实例的设置页。

### 构建与运行（需要 .NET SDK 10，Windows）

托盘项目目标框架是 `net48`（Windows 10 1903+ / Windows 11 系统自带 .NET Framework 4.8）：引用程序集由 NuGet `Microsoft.NETFramework.ReferenceAssemblies` 提供，用 .NET SDK 即可构建，不需要本机安装 .NET Framework Targeting Pack。

```bash
dotnet build tray/BloodBarTray.csproj -c Release
dotnet run --project tray -c Release                              # 启动托盘（启动即显示大面板；无密钥时叠加设置窗）
./tray/bin/Release/net48/BloodBarTray.exe --selftest              # 无 UI 自检（191 项）
./tray/bin/Release/net48/BloodBarTray.exe --preview out.png popup-curve dark   # 开发用：导出预览图（popup-curve|popup-stats|popup-curve-prev|settings|icons|widget-h|widget-v|widgets（虚拟数据拼图）|dashboard|dashboard-stats|dashboard-flyout|dashboard-sidehover|dashboard-single|dashboard-empty|dashboard-long 等；预览使用独立临时数据目录，不读写真实 state.json）
```

打包安装包（输出到 `dist/`，已 gitignore）：需要本机安装 [NSIS 3](https://nsis.sourceforge.io/)（`makensis.exe` 在 PATH 或默认 Program Files 目录，也可用环境变量 `MAKENSIS` 指定）：

```bash
powershell -ExecutionPolicy Bypass -File scripts/build_installer.ps1 -Version 0.3.0
# 产物：dist/BloodBarTray-v0.3.0-setup.exe
```

> 开机自启：托盘右键菜单勾选「开机自启」即可（写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，值为当前 exe 路径；移动 exe 位置后需重新勾选）。

> 托盘与 Chrome 扩展的数据相互独立：托盘不读取 `chrome.storage.local`，首次运行需在设置窗重新填写分组与密钥。

## 关键限制

- **浏览器完全退出后扩展无法采样**（MV3 生命周期）；Chrome 启动时若已超过采样周期会立即补采一次。
- 今日上限按自然月工作日（周一至周五，不含法定节假日/调休）滚动计算；只在当日曲线且 Y 轴尺度已覆盖上限时显示。
- 独立运行，不读写其它工具的本地数据文件；扩展的密钥仅保存在用户本机 `chrome.storage.local`，托盘的密钥仅保存在 `%APPDATA%\BloodBarTray\state.json`，均只用于请求所属分组配置的 Base URL。
- 托盘应用不随 Chrome 扩展安装，需要单独下载安装（`BloodBarTray-v<version>-setup.exe`）；不是 Windows 服务，需保持当前用户登录并运行该托盘进程（可勾选「开机自启」）。
