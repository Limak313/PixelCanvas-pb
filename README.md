# PixelCanvas 像素画布

[简体中文](README.md) | [English](README.en.md)

[![CI](https://github.com/Limak313/PixelCanvas-pb/actions/workflows/ci.yml/badge.svg)](https://github.com/Limak313/PixelCanvas-pb/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/Limak313/PixelCanvas-pb)](https://github.com/Limak313/PixelCanvas-pb/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)

原生 Windows 桌面像素画工具（C# WinForms / .NET 10），内置零外部重型依赖的跨平台核心库与本地 stdio MCP 服务：核心逻辑与文件级 MCP 导出为跨平台 `net10.0`，可在 Linux/macOS 构建并运行；实时画布窗口宿主运行于 Windows 桌面。

## 功能简介

- **画布**：默认 32×32；预设 8/16/32/64/128/256/512；支持自定义 4–512（可非正方形），支持 9 宫格锚点无损扩边 / 裁剪（保留全部帧与图层，可用 `Ctrl+Z` 撤销），透明格显示棋盘格。
- **绘画工具与选区**：画笔（B）、橡皮（E）、取色器（I）、油漆桶（G）、渐变（D），以及直线、矩形、椭圆（支持实心/空心切换 `U` 与 `Shift` 约束绘制 45°/正方/正圆）和选区（支持全选、取消、剪切、删除、水平/垂直翻转、90°/180° 旋转、最近邻缩放及 Windows 系统剪贴板 PNG 透明图互通）；画笔大小 1–32，右键快速取色；右侧栏顶部提供 1:1 / 适应实时预览与独立循环动画预览。
- **对称绘制**：水平镜像 / 垂直镜像独立开关，可同时开启（一点对称 4 点）。
- **图层与帧动画**：最多 32 图层（支持新建、删除、显隐、上下移、双击/快捷重命名、复制与向下合并）、128 帧（总图层像素上限 2200 万），1–60 FPS 循环播放，时间轴拖拽排序（可撤销）与红蓝洋葱皮。在「帧属性」中可设置标签和单帧时长，预览和 GIF 沿用帧时长。
- **调色板与颜色替换**：内置 32 色 DawnBringer（DB32）+ 系统原生取色器，支持当前层批量换色与 `.pxpal` / `.hex`（Lospec）/ `.gpl`（GIMP）通用色板读写（支持拖放导入）。
- **多格式无损导出**：
  - **PNG**：1×–16× 最近邻放大，透明背景保留，手写纯托管编码器（不依赖 `System.Drawing`）。
  - **SVG**：相邻同色像素合并为 `<rect>` 矢量色块，任意缩放不失真。
  - **GIF**：循环动图，支持自动 255 色量化或工程固定索引调色板。
  - **精灵表 / 序列帧**：可自定义列数、放大倍数与命名，并支持本机导出预设复用。勾选「同时导出帧布局 JSON」可生成 `.png.json`，提供帧坐标、尺寸、顺序、标签和时长。
- **工程与安全恢复**：`.pxproj`（UTF-8 JSON + 行 RLE 编码，支持命令行传入路径、窗口拖放打开工程/色板/参考图及最近工程列表 `Ctrl+Shift+O`），支持 64 MiB 像素撤销栈和结构快照。每分钟在后台保存修改过的工程副本及配对的 `.undo` 日志。启动时可从恢复列表选择副本，遇到损坏项可以继续选择其他副本。窗口位置、边栏布局与常用画布偏好自动持久化。
- **导入透明度**：导入为新帧或粘贴外部图片时，alpha 低于 128 的像素视为透明，其余为不透明。发生半透明转换时状态栏会提示。
- **参考图与沉浸模式**：本地图片底图（不透明度与显隐可调，不进入工程与导出）；F11 全屏画图、F1 快捷键、F2 状态面板、高 DPI 整数倍缩放。
- **中/英双语桌面界面**：默认跟随系统语言自动切换简体中文 / English，可通过窗口右下角状态栏语言菜单（`中文 ▾` / `EN ▾`）实时热切换并持久化，也支持通过环境变量 `PIXELCANVAS_LANG`（`auto` / `zh-CN` / `en`）覆盖。
- **本地 MCP 服务**：通过仅限当前用户的命名管道连接运行中的画布，不监听网络端口；Windows 下暴露 8 个分组工具（覆盖 83 个动作），Linux/macOS 自动裁剪为文件级 `pixelcanvas_project` 与 `pixelcanvas_tool_info`。详见 [MCP.md](MCP.md)。
- **自动更新与崩溃报告**：每 24 小时检查一次 [GitHub Releases](https://github.com/Limak313/PixelCanvas-pb/releases)，下载前由用户确认，强制校验 `.sha256` 侧车并支持签名完整性与指纹固定；崩溃默认仅写本地报告（不含工程内容、用户名或机器名）。

## 界面预览

32×32 四图层工程：左侧工具与画布尺寸，中间画布，右侧调色板与图层列表，底部帧时间轴。

![主界面](docs/images/main-window.png)

放大到 15× 并开启网格，逐像素绘制与取色效果：

![网格细节](docs/images/grid-detail.png)

5 帧眨眼动画，由 `canvas_export_gif` 以 8× 放大导出：

![演示动画](docs/images/demo.gif)

## 动画与精灵表导出

1. 选中时间轴中的帧，点击「帧属性」填写标签。取消勾选「使用工程帧率」可为当前帧指定毫秒时长，适合在动作中加入停顿。
2. 用右侧的独立动画预览检查节奏，或导出 GIF。未指定时长的帧按工程帧率播放。
3. 在时间轴点击「精灵表」，设置每行帧数，勾选「同时导出帧布局 JSON」。例如导出 `walk.png` 会同时生成 `walk.png.json`，其中记录左上角为原点的帧坐标、缩放后的尺寸、标签和时长。

## 下载与安装（最终用户）

前往 [GitHub Releases](https://github.com/Limak313/PixelCanvas-pb/releases) 下载适合您设备架构的包（最低支持 Windows 10）：

1. **推荐：自包含安装包**（`PixelCanvas-<version>-win-x64-setup.exe` 或 `win-arm64-setup.exe`，约 52 MB）
   - 双击运行，支持简体中文 / 英文安装向导；安装到当前用户目录 `%LOCALAPPDATA%\Programs\PixelCanvas`，无需管理员权限、无需预装 .NET 10。
   - 自动创建开始菜单项、可选桌面快捷方式与 `App Paths`（可在“运行”中直接输入 `PixelCanvas` 启动），卸载走“设置 → 应用”，不会删除您的工程与导出文件。
   - 所有发行资产均在 `SHA256SUMS.txt` 与对应 `.sha256` 文件中提供校验和，可用 `Get-FileHash -Algorithm SHA256 <file>` 核对。
   - **关于 SmartScreen 提示**：若当前版本尚未配置受信任 CA 代码签名证书，首次运行可能提示“未知发布者”，核对 SHA-256 一致后选择“更多信息 → 仍要运行”即可。
2. **便携免安装 / Agent 集成**
   - `PixelCanvas-<version>-<rid>-slim.zip`：框架依赖精简包（约 1 MB，需已安装对应架构的 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)）。
   - `PixelCanvas-Agent-<version>-<rid>.zip`：自包含免安装包（内置完整运行时与 MCP 服务）。
   - `pixelcanvas-plugin-<version>.zip`：本地 Agent 插件包（x64）。
   - 解压后双击 `launch-canvas.cmd` 启动画布，或执行 `.\generate-mcp-config.ps1` 生成本地 MCP 客户端配置片段。

## 从源码构建与测试

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（Windows 可执行 `winget install Microsoft.DotNet.SDK.10`）。版本号由根目录 [Directory.Build.props](Directory.Build.props) 集中管理。

```powershell
# 一键 Release 构建并运行全量无头测试（Core + Windows，排除 InteractiveUI）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-and-test.ps1

# 连同真实消息泵 InteractiveUI 冒烟组一起运行（需已登录交互式桌面）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-and-test.ps1 -Ui

# 收集覆盖率并生成 HTML 报告（需安装 dotnet-reportgenerator-globaltool）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-and-test.ps1 -Coverage
```

或使用 `dotnet` CLI 分步执行（Linux/macOS 可直接运行核心库与无头 MCP 测试）：

```bash
dotnet build PixelCanvas.Core.Tests/PixelCanvas.Core.Tests.csproj -c Release -warnaserror
dotnet test PixelCanvas.Core.Tests/PixelCanvas.Core.Tests.csproj -c Release
```

Windows 全量解决方案：

```powershell
dotnet format whitespace PixelCanvas.slnx --verify-no-changes
dotnet build PixelCanvas.slnx -c Release -warnaserror
dotnet test PixelCanvas.slnx -c Release --filter "Category!=InteractiveUI"
dotnet run --project PixelCanvas/PixelCanvas.csproj -c Release
```

### 仓库结构

- `PixelCanvas.Core/` — 跨平台核心库（`net10.0`：像素模型、工程读写、撤销日志、PNG/GIF/SVG/精灵表/序列帧导出、更新与崩溃模型）
- `PixelCanvas.Mcp/` — 跨平台 stdio MCP 宿主（`net10.0`）
- `PixelCanvas/` — Windows WinForms 桌面界面（`net10.0-windows`）
- `PixelCanvas.Core.Tests/` & `PixelCanvas.Tests/` — xUnit 单元测试、Golden 像素比对、控件事件测试与消息泵冒烟
- `pixelcanvas-plugin/` — Agent 插件清单与技能源码模板（仓库不提交二进制，打包时动态注入）
- `scripts/` — 构建测试（`build-and-test.ps1`）、便携包与插件打包（`package-mcp.ps1`）、跨进程 MCP 冒烟（`verify-mcp-package.ps1`）
- `installer/` — Inno Setup 安装包生成（`build-installer.ps1`）、静默装卸验收（`verify-installer.ps1`）、本地测试证书工具（`new-dev-cert.ps1`）
- `deploy/` — 便携部署包随附说明与脚本模板

## 自动更新与崩溃报告

- **更新源**：固定为 `Limak313/PixelCanvas-pb` 的最新正式 Release；仅接受附带 `.sha256` 侧车的安装包，下载完成后先核验 SHA-256 与文件大小。
- **偏好与管理**：默认每 24 小时检查一次。点击窗口右下角状态栏“检查更新”可手动检查，即使当前已是最新版本也会弹出设置窗口，可随时关闭“启动时自动检查更新”、访问 Releases 页面或打开崩溃报告目录；也可通过环境变量 `PIXELCANVAS_DISABLE_UPDATE_CHECK=1` 禁用启动检查。
- **签名者固定（可选）**：设置 `PIXELCANVAS_UPDATE_SIGNER_THUMBPRINT=<40位SHA-1指纹>` 后，安装前会通过 `WinVerifyTrust` 校验 PE Authenticode 签名完整性并比对证书指纹。
- **崩溃报告**：默认仅写入 `%LOCALAPPDATA%\PixelCanvas\CrashReports`（同名 `.json` 与 `.txt`），不采集工程像素、用户名或机器名。仅当显式设置 `PIXELCANVAS_CRASH_ENDPOINT=https://...`（调试时允许本机回环 HTTP）才联网上报；如需鉴权可配置 `PIXELCANVAS_CRASH_TOKEN`。

## 打包与代码签名

```powershell
# 生成精简包 + Agent 插件包（默认 win-x64）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-mcp.ps1

# 仅构建并打包 Agent 插件 zip（产物位于仓库根目录，不污染源码树）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-mcp.ps1 -PluginOnly

# 同时生成 Slim 与 Bundle，支持交叉编译 win-arm64
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-mcp.ps1 -Mode All -Rid win-arm64 -NoPlugin

# 生成并验收 Windows 安装包（需预先安装 Inno Setup 6）
powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\build-installer.ps1 -Rid win-x64
powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\verify-installer.ps1 -Rid win-x64
```

配置受信任 CA 签发的代码签名证书（OV/EV）后，可通过 `-SignPfxPath` / `-SignPfxPassword`、环境变量 `PIXELCANVAS_SIGN_PFX*` / `PIXELCANVAS_SIGN_THUMBPRINT`，或在 GitHub Secrets 中配置 `PIXELCANVAS_SIGN_PFX_BASE64` + `PIXELCANVAS_SIGN_PFX_PASSWORD` 同时签名 `PixelCanvas.exe`、`PixelCanvas.Mcp.exe` 与安装包外壳。本地验证签名链路可使用 `.\installer\new-dev-cert.ps1` 生成自签名测试证书（写入被 `.gitignore` 排除的 `.signing\`）。

## 参与贡献与安全反馈

- 贡献指南见 [CONTRIBUTING.md](CONTRIBUTING.md)
- 安全策略与漏洞上报见 [SECURITY.md](SECURITY.md)
- 行为准则见 [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)
- 版本变更历史见 [CHANGELOG.md](CHANGELOG.md)

## 许可

基于 [MIT License](LICENSE) 开源。第三方运行时（.NET / WinForms）遵循其各自许可。
