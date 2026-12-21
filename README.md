# 血条余额（genius-battery）

Chrome 扩展（Manifest V3）：在浏览器工具栏用「圆环血条」图标显示 API 额度余量，点击弹出小窗查看当前密钥详情、当日消耗曲线（可回看近 30 天，含按尺度条件显示的今日上限参考线）与每日统计。支持多个 baseUrl 分组、每组多个密钥、可选采样周期。

另附带一个独立的 **Windows 托盘应用**（`tray/`，C# / .NET 10 WinForms）：任务栏托盘图标 + 同款弹窗，自己保存配置、独立采样，**关闭 Chrome 也能持续更新**。

> 状态：**设计定稿，已实现**。唯一事实源是 [`docs/SPEC.md`](docs/SPEC.md)，视觉原型在 `prototype/`。

## 定稿信息

| 项 | 值 |
|---|---|
| 显示名（扩展 name / 界面标题） | **血条余额** |
| 项目名 / 仓库名 | `genius-battery` |
| 类型 | Chrome MV3 扩展，纯原生 HTML/CSS/JS，无构建、无依赖、无远程脚本；外加 `tray/` Windows 托盘应用（C# WinForms，独立运行） |
| 采样周期选项 | 5 / **10（默认）** / 20 / 30 / 60 / 120 分钟（全局一个设置） |
| 首个适配器 | `packy`（Packy 用量接口）；架构预留其它 baseUrl / 适配器 |
| 展示入口 | 工具栏图标（圆环进度 + 中心百分比 + hover 文本）→ 点击弹出 popup 小窗；**不打开网页、不起本地服务** |

## 功能要点

1. **多分组**：一个分组 = 一个 Base URL（+ 适配器），可增删；同一 Base URL 下支持添加多个密钥。
2. **采样周期**：5 / 10 / 20 / 30 / 60 / 120 分钟，默认 10 分钟。
3. **工具栏图标**：细圆环进度 + 中心大号自绘百分比数字（不使用 Chrome badge；按 16/32/48px 原生绘制、深色内盘，环贴满整个图标），颜色按剩余档位：≥50% 绿 / 20–50% 橙 / <20% 红；hover 显示「血条余额 · 分组/密钥 · 剩余 ¥x / ¥y（z%）」。采样失败（仅当前图标展示密钥）显示红环 + `!`；未配置显示灰色空环。
4. **设置页**：增删分组/多密钥、采样周期、密钥掩码与复制按钮；工具栏图标展示哪个密钥由 popup 顶栏最后选择的密钥决定（记住选择）。每个密钥行有余额进度条；**总剩余额度进度条**（全部密钥 > 1 时显示）：多分组在页面最上方显示全部分组合计，单分组在该分组卡片内显示本分组合计；有上次成功数据的密钥都计入（采样失败沿用上次成功的也计入，已用尽计 0，从未采样不计入）。
5. **Popup 小窗**：
   - 顶栏：密钥切换（按钮宽度随文本自适应，点击展开菜单直接切换，一屏只展示选中的密钥）+ 图标式刷新按钮（请求中转圈至少完整一圈 800ms，成功后变 ✓ 并禁用 3 秒）；环形仪表（68px，百分比 13px，三档颜色：≥50% 绿 / 20–50% 橙 / <20% 红）+ 右侧三行数据 + 错误条；宽 360px，无圆角、无外层边框。
   - **主题**：跟随浏览器 `prefers-color-scheme` 自动切换深/浅色两套配色；SVG 图表颜色同步跟随。
   - **当日曲线** tab：日期导航 `‹ 12-18 今天 ›` 居中（可回看近 30 天，右侧「回到今天」）；Y 轴刻度 + hover 浮层；额度重置点用橙色竖虚线 + 空心点 +「额度重置」标出；今天在 Y 轴尺度已覆盖**今日上限**（滚动版：`(当前剩余 + 今日已用) ÷ 含今天剩余工作日数`，同一天内固定）时显示蓝色虚线参考线 + 标签（低消耗时不画，也不拉大 Y 轴；历史日不显示）。
   - **每日统计** tab：近 7 / 14 / 30 天柱状图（悬停看值、点击柱子跳到当日曲线），不显示今日上限线。
   - 两个 tab 面板等高（196px），切换时弹窗不跳动；底栏设置入口。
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
│   └── SPEC.md               完整实现规格（数据模型、适配器、采样规则、UI 规格、验收清单）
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
│   ├── icons/                icon16/32/48/128.png
│   ├── scripts/gen-icons.mjs 生成图标 PNG（node extension/scripts/gen-icons.mjs）
│   └── tests/                Node 单测（仓库根目录 node --test）
├── tray/                     Windows 托盘应用（C# / .NET 10 WinForms，方案 A 独立采样）
│   ├── BloodBarTray.csproj
│   ├── Program.cs            入口（--selftest 自检 / --preview 原型截图）
│   ├── Models.cs  Storage.cs 数据模型与 %APPDATA%\BloodBarTray\state.json 读写
│   ├── Logic.cs              适配器、采样、今日消耗/重置/今日上限算法（镜像扩展口径）
│   ├── IconPainter.cs        托盘圆环图标（GDI+ 自绘）
│   ├── Theme.cs  Startup.cs  深浅配色（跟随系统）/ 开机自启（HKCU Run）
│   ├── UiControls.cs         自绘图表、按钮、菜单渲染
│   ├── PopupForm.cs          托盘弹出的 360px 面板
│   ├── SettingsForm.cs       设置窗（采样周期 / 分组 / 多密钥）
│   ├── TrayContext.cs        托盘图标、菜单、定时采样
│   ├── SelfTest.cs           无 UI 自检（84 项）
│   └── Preview.cs            开发用原型截图（--preview）
├── scripts/
│   ├── pack_extension.py     打包扩展 zip（--version 注入版本号，默认取 manifest 版本）
│   └── check_tag_version.py  校验发布 tag 格式（vX.Y.Z）与递增
├── .github/workflows/
│   ├── ci.yml                push main / PR：扩展单测 + 托盘构建自检
│   └── build-release.yml     push v* tag：校验 tag → 构建 → GitHub Release
└── prototype/                视觉定稿原型（扩展与托盘共用）
    ├── popup-history.html    新功能定稿原型（当日曲线回看含条件性今日上限线 + 每日统计 + 额度重置）
    ├── popup.html            初版 Popup 原型
    ├── options.html          定稿设置页原型
    ├── toolbar.html          初版工具栏电池图标 5 种状态 + hover 文本规则
    ├── toolbar-icons.html    工具栏图标重设计方案（方案 C 定稿：圆环 + 自绘数字）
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
  2. `test-extension` / `build-extension` / `build-tray`：**版本号以 tag 为准**（tag 去掉 `v`）——自动注入 zip 内 `manifest.json` 的 `version`，并通过 `-p:Version=` 写入托盘 exe 文件版本；**不需要在代码里改版本号**（仓库内 `manifest.json` / `.csproj` 的版本字段只是本地开发默认值）。
  3. `release`：创建 GitHub Release，附件：
     - `genius-battery-extension-v<version>.zip`（Chrome 扩展）
     - `BloodBarTray-v<version>-win-x64.exe`（Windows 托盘单文件 exe）

发布新版本只需打 tag 并推送（tag 必须递增）：

```bash
git tag v0.3.0
git push origin v0.3.0
```

## Windows 托盘应用（`tray/`）

方案 A：托盘独立运行——自己存配置、独立采样，**不依赖 Chrome，浏览器关着也能更新**。算法与展示口径与扩展一致（今日消耗/额度重置/今日上限滚动算法、圆环图标配色、余额进度条、已用尽/失败处理）。

- **任务栏监控组件**（Argus 风格）：贴在 Windows 任务栏通知区旁边的小指标块——`剩余` 小标签 + 大号百分比（≥50% 绿 / 20–50% 橙 / <20% 红）+ 今日累计消耗 sparkline。**圆角窗口**（圆角外露出任务栏本身）；底色比面板略浅。**鼠标悬停**展开完整面板，移出自动收起；点击组件打开设置页；右键组件弹菜单。横竖自适应：横向任务栏高度跟随任务栏、宽度随 DPI 内容自适应；竖向任务栏（左右停靠）宽度跟随任务栏宽度、竖排显示。**避让任务栏上的其它第三方组件**（如 Argus 的 CPU/内存块）：检测任务栏子窗口中其它进程的组件，重叠时自动沿任务栏方向顺延让位（其它组件消失后自动回到原位）。配色跟随 **Windows 任务栏深浅**（`SystemUsesLightTheme`，深色任务栏用深色块 + 浅色文字，不随应用主题变白）。Win10 直接 `SetParent` 嵌入 `Shell_TrayWnd`（随任务栏显隐）；Win11 等无法嵌入时退化为贴靠任务栏的 TopMost 悬浮条。
- **面板**（悬停任务栏组件展开）：380px 圆角无边框（顶栏小圆环 + 标题 + 密钥下拉；大号白色百分比 + 右侧细 sparkline；剩余 / 已用 / 今日消耗三列指标；纯文字 tab + 下划线与图表；「全部密钥」列表带细进度条，可点击切换）；底部设置与刷新。
- **托盘图标**：同款圆环 + 中心数字（≥50% 绿 / 20–50% 橙 / <20% 红；已用尽暗红环 + `0`；失败红环 + `!`；未配置灰空环），鼠标悬停显示「血条余额 · 分组/密钥 · 剩余 ¥x / ¥y（z%）」。
- **左键点击托盘**：打开设置页。
- **右键菜单**：主题 ▸（跟随系统 / 浅色 / 深色）/ 设置… / 立即刷新 / 开机自启（写 `HKCU\...\Run`）/ 退出。
- **设置窗**：自绘无边框圆角窗口 + 三张卡片分区（通用：采样周期 / 主题 / 开机自启；分组：分组名、Base URL、只读适配器；密钥：列表 + 名称 / secret 掩码 / 显示明文），取消 / 保存。
- **主题**：`settings.theme` = `system`（默认，跟随 Windows 应用主题）/ `light` / `dark`，设置页与托盘右键菜单均可切换，即时生效并持久化。
- **稳定性**：全局异常兜底写 `%APPDATA%\BloodBarTray\crash.log`；采样结果统一切回 UI 线程；`state.json` 读写加锁；下拉/密钥菜单复用同一 `ContextMenuStrip`（不在 Closed 回调里同步 Dispose，避免 `ObjectDisposedException` 导致切换密钥失败或进程退出）；Explorer 重启（`TaskbarCreated`）自动重建托盘图标与任务栏组件；重复启动会唤起已有实例的设置页。
- **数据位置**：`%APPDATA%\BloodBarTray\state.json`（结构与扩展 state 一致；文件损坏时备份为 `.bad` 后从空白开始）。
- **单实例**：重复启动不新开进程，打开已有实例的设置页。

### 构建与运行（需要 .NET 10 SDK，Windows）

```bash
dotnet build tray/BloodBarTray.csproj -c Release
dotnet run --project tray -c Release                              # 启动托盘（首次运行会打开设置窗）
./tray/bin/Release/net10.0-windows/BloodBarTray.exe --selftest    # 无 UI 自检（84 项）
./tray/bin/Release/net10.0-windows/BloodBarTray.exe --preview out.png curve dark   # 开发用：导出预览图（curve|stats|settings|icons|widget-h|widget-v）
```

发布分发产物（单文件 exe，直接输出到 `dist/`，已 gitignore）：

```bash
dotnet publish tray/BloodBarTray.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o dist
# 产物：dist/BloodBarTray.exe（单文件，双击即可运行）
```

> 开机自启：托盘右键菜单勾选「开机自启」即可（写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，值为当前 exe 路径；移动 exe 位置后需重新勾选）。

- 默认发布为**框架依赖**单文件（约 270 KB）：目标机器需要安装 .NET 10 Desktop Runtime（WinForms）；若需要免运行时，把 `--self-contained false` 改为 `true`（体积约 150 MB）。

> 托盘与 Chrome 扩展的数据相互独立：托盘不读取 `chrome.storage.local`，首次运行需在设置窗重新填写分组与密钥。

## 关键限制

- **浏览器完全退出后扩展无法采样**（MV3 生命周期）；Chrome 启动时若已超过采样周期会立即补采一次。
- 今日上限按自然月工作日（周一至周五，不含法定节假日/调休）滚动计算；只在当日曲线且 Y 轴尺度已覆盖上限时显示。
- 独立运行，不读写其它工具的本地数据文件；扩展的密钥仅保存在用户本机 `chrome.storage.local`，托盘的密钥仅保存在 `%APPDATA%\BloodBarTray\state.json`，均只用于请求所属分组配置的 Base URL。
- 托盘应用不随 Chrome 扩展安装，需要单独构建 / 运行；不是 Windows 服务，需保持当前用户登录并运行该托盘进程（可勾选「开机自启」）。
