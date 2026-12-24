# Genius Battery

监控 API 额度余量的两个独立客户端：**Chrome 扩展**（MV3）与 **Windows 托盘应用**（.NET Framework 4.8，免运行时）。

圆环图标显示当前密钥的剩余百分比，点开查看余额、当日消耗曲线（可回看近 30 天，含今日上限参考线）与每日统计；支持多分组、多密钥、可选采样周期。

> 详细规格见 [`docs/SPEC.md`](docs/SPEC.md)，视觉原型在 `prototype/`。

## 界面预览

> 截图均使用**演示数据**，不是真实密钥或余额。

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

任务栏组件曲线（10 组虚拟数据）：

![任务栏组件虚拟数据](docs/screenshots/tray-widgets-dark.png)

应用图标（扩展 / 安装器 / 快捷方式 / exe 与任务栏按钮 / 窗口 / 托盘共用同一套）：

![应用图标资产](docs/screenshots/icon-set.png)

## 下载与安装

从 [Releases](https://github.com/Pius-x/genius-battery/releases) 下载对应产物：

| 产物 | 说明 |
|---|---|
| `genius-battery-tray-v<version>-setup.exe` | **Windows 托盘应用**安装包（Windows 10 1903+ / 11 x64，约 500 KB；系统自带 .NET Framework 4.8，**无需安装运行时**） |
| `genius-battery-extension-v<version>.zip` | **Chrome 扩展**（解压后「加载已解压的扩展程序」） |

### Windows 托盘应用

1. 双击 `genius-battery-tray-v<version>-setup.exe` 安装（默认 `C:\Program Files\BloodBarTray`，可自选目录），完成页可勾选立即运行。
2. 启动即显示大面板；首次没有密钥时会弹出设置页，填好 Secret 保存即可开始采样。
3. 常驻系统托盘：左键打开大面板，右键菜单为「主题 / 设置… / 立即刷新 / 开机自启 / 退出」；关闭窗口不退出进程。
4. 数据保存在 `%APPDATA%\BloodBarTray\state.json`（与安装目录无关）；覆盖安装/升级不会丢失配置。

### Chrome 扩展

解压 `genius-battery-extension-v<version>.zip` → 打开 `chrome://extensions` 开启「开发者模式」→「加载已解压的扩展程序」选择解压目录（含 `manifest.json` 的那一层）。

## 功能要点

- **多分组 / 多密钥**：一个分组 = 一个 Base URL（适配器 `packy`），同组可加多个密钥；可增删。
- **采样周期**：5 / **10（默认）** / 20 / 30 / 60 / 120 分钟。
- **图标**：圆环进度 + 中心自绘百分比（不使用 Chrome badge），档位色 ≥50% 绿 / 20–50% 橙 / <20% 红；失败 `!`、用尽 `0`、未配置灰环。托盘版可在「应用图标 / 环形百分比」间切换。
- **面板**：环形仪表 + 剩余 / 已用 / 今日消耗 / 今日上限 + 当日曲线（日期回看 30 天，含额度重置点与今日上限参考线）+ 每日统计（7/14/30 天柱状图）。
- **额度重置与用尽**：同一天读数回落视为额度重置，当日消耗继续累加并标记 `reset`；额度用尽（正常状态）记为 `exhausted`，充值或重置后自动恢复；网络错误等才算采样失败。采样失败不会清空面板——继续显示上次成功的数据，顶栏更新按钮旁出现红色感叹号（悬停看原因、点击看完整详情与时间）。
- **总剩余**：多密钥时显示「总剩余」进度条，点开密钥浮窗切换展示的密钥。
- **主题**：深色（默认）/ 浅色 / 跟随系统，扩展与托盘同一套配色。

## Windows 托盘应用（`tray/`）

C# / .NET Framework 4.8 WinForms（net48，系统自带免运行时），独立采样、独立存储，**不依赖 Chrome，关掉浏览器也能持续更新**。

- **任务栏监控组件**：贴在任务栏通知区旁（Win10 嵌入 `Shell_TrayWnd` 真正占位，Win11 退化为贴靠悬浮条），半透明底板，显示剩余 % + 今日消耗 + 最近 4 小时曲线；横向 / 竖向任务栏与宽高变化自适应；避让 Argus 等其它任务栏组件。设置页「组件样式」可独立开关 剩余百分比 / 今日消耗 / 曲线展示，三项全关即隐藏组件。
- **悬停小面板 / 点击大面板**：悬停组件展开小面板，点击打开大面板；大面板右缘「总剩余」半边进度条，点击滑出密钥浮窗。
- **自动检查更新**：启动 5 秒后检查一次、之后每 60 分钟检查 GitHub Releases 最新版本；有新版本时大面板 / 小面板关闭按钮左侧出现更新提醒按钮（下载图标 + 橙点），点击下载安装包到临时目录，完成后询问是否立即退出并安装。
- **其他**：托盘图标样式、开机自启、单实例、全局异常兜底（`%APPDATA%\BloodBarTray\crash.log`）。

## 构建与自测

需要 .NET SDK 10（Windows）：

```bash
dotnet build tray/BloodBarTray.csproj -c Release
./tray/bin/Release/net48/BloodBarTray.exe --selftest     # 无 UI 自检（227 项）
node --test                                              # 扩展单测（32 项）
```

打包安装包（需要 [NSIS 3](https://nsis.sourceforge.io/)）：

```bash
powershell -ExecutionPolicy Bypass -File scripts/build_installer.ps1 -Version 0.4.3
# 产物：dist/genius-battery-tray-v0.4.3-setup.exe
```

打包扩展 zip（`extension/` 下运行时文件，`manifest.json` 位于 zip 根目录）：

```bash
python scripts/pack_extension.py --version 0.4.3
# 产物：dist/genius-battery-extension-v0.4.3.zip
```

## 发布

推送一个递增的 `v*` tag 触发 GitHub Actions 构建并创建 Release（版本号取自 tag，无需改代码）：

```bash
git tag v0.4.3
git push origin v0.4.3
```

- `ci.yml`：push `main` / PR 时跑扩展单测 + 托盘构建自检。
- `build-release.yml`：校验 tag 格式（`vX.Y.Z`）与递增 → 打包扩展 zip、构建 NSIS 安装包并自检 → 创建 Release（附件为上面两个产物）。

## 关键限制

- 浏览器完全退出后扩展无法采样（MV3 生命周期）；Chrome 启动时若已超过采样周期会立即补采一次。
- 今日上限按自然月工作日（周一至周五，不含法定节假日/调休）滚动计算；只在当日曲线且 Y 轴尺度已覆盖上限时显示。
- 独立运行：扩展密钥存 `chrome.storage.local`，托盘密钥存 `%APPDATA%\BloodBarTray\state.json`，互不读取，均只用于请求所属分组配置的 Base URL。
- 托盘应用不是 Windows 服务，需保持当前用户登录并运行该进程（可勾选「开机自启」）。
