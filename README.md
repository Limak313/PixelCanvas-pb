# PixelCanvas 像素画布

[简体中文](README.md) | [English](README.en.md)

[![CI](https://github.com/Limak313/PixelCanvas-pb/actions/workflows/ci.yml/badge.svg)](https://github.com/Limak313/PixelCanvas-pb/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/Limak313/PixelCanvas-pb)](https://github.com/Limak313/PixelCanvas-pb/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)

**在 Windows 上画出像素世界，逐帧赋予它动感，再导出 GIF 或游戏精灵表。**

[下载 Windows 版](https://github.com/Limak313/PixelCanvas-pb/releases/latest) · [拆解动画](#月海列车) · [选择导出格式](#选择导出格式) · [接入 MCP](MCP.md) · [从源码运行](#从源码运行)

<p align="center">
  <img src="docs/images/demo.gif" width="448" alt="樱花飘过石桥，红色列车驶过月光下的海湾，暖黄车窗倒映在水里">
  <br>
  <strong>月海列车</strong> · 96 帧 · 7 层 · 7.68 秒循环
  <br>
  <a href="docs/examples/moon-train.pxproj?raw=true">下载可编辑工程</a> · <a href="docs/images/main-window.png">查看编辑器界面</a>
</p>

> 本页介绍 `main` 分支。已发布的 [v1.2.0](https://github.com/Limak313/PixelCanvas-pb/releases/tag/v1.2.0) 早于本轮更新。要使用完整的 8 位透明度、GIF 双模式和新的工程恢复逻辑，请从源码运行。

## 下载与安装

前往 [Releases](https://github.com/Limak313/PixelCanvas-pb/releases/latest)，展开 **Assets**。Windows 10 及以上用户通常选择 **`win-x64-setup.exe`** 结尾的文件，Windows on Arm 设备选择 **`win-arm64-setup.exe`**。

| 你的需求 | 选择的文件 | 使用方式 |
| --- | --- | --- |
| 日常绘画 | `PixelCanvas-…-setup.exe` | 双击安装到当前用户目录，自带运行时，无需管理员权限 |
| 解压即用，或连接 AI 客户端 | `PixelCanvas-Agent-….zip` | 自带运行时和 MCP 服务，解压后运行 `launch-canvas.cmd` |
| 已安装 [.NET 10 桌面运行时](https://dotnet.microsoft.com/download/dotnet/10.0) | `PixelCanvas-…-slim.zip` | 选择与运行时架构一致的精简包 |
| 安装本地 Agent 插件 | `pixelcanvas-plugin-….zip` | 适用于 Windows x64，参阅[插件目录](pixelcanvas-plugin/) |

可用 PowerShell 的 `Get-FileHash -Algorithm SHA256 文件路径` 与发行页的 `SHA256SUMS.txt` 核对。安装版默认位于 `%LOCALAPPDATA%\Programs\PixelCanvas`。升级前请先保存工程并关闭画布。

## 月海列车

[下载示例工程](docs/examples/moon-train.pxproj?raw=true)，用 `main` 分支构建的 PixelCanvas 打开。点击「播放」看完整循环，再暂停，沿时间轴逐帧观察。原画为 **224 × 128 像素**，每帧 **80 毫秒**。

1. **看列车怎样穿过画面。** 对比第 1 帧和第 2 帧，桥的位置没变，列车向右移动了 4 像素。再从第 96 帧切回第 1 帧，车身同样前进 4 像素。
2. **找出水里的灯光。** 在第 1 帧隐藏 `Train`，车窗下方的暖色光带还在。它们画在 `Sea` 层，透过 `Bridge` 的桥洞显现。
3. **拆开前景和远景。** 切到第 48 帧，列车快要驶出画面。依次隐藏 `Petals` 和 `Cherry blossoms`，看看飘落的花瓣和近处的枝头怎样衬托远方的海湾。
4. **试着改一帧。** 先另存一份工程，选中 `Train`，给当前帧的一扇车窗换色。播放时会看到车灯闪了一下。选择 2 倍导出，可得到 448 × 256 的 GIF。

<details>
<summary>常用快捷键、绘画工具和画布规格</summary>

| 操作 | 快捷键 |
| --- | --- |
| 画笔、橡皮、取色、填充、渐变 | `B`、`E`、`I`、`G`、`D` |
| 快速取色、约束形状、切换实心 | 右键、`Shift`、`U` |
| 撤销、最近工程 | `Ctrl+Z`、`Ctrl+Shift+O` |
| 快捷键帮助、状态面板、沉浸模式 | `F1`、`F2`、`F11` |

- **画布**支持非正方形。新建时每边 4–512 像素，扩边或裁剪时每边 1–1024 像素。九宫格锚点决定保留的位置，调整会应用到所有帧和图层。
- **绘画**可开启水平或垂直镜像，选区支持翻转、旋转和最近邻缩放。参考图只在编辑时显示。内置 DB32 色板，支持 `.pxpal`、`.hex` 和 `.gpl`。
- **动画**支持最多 32 层、128 帧、1–60 FPS，所有帧的图层合计最多 2200 万像素。右下角可在中文和英文之间切换。

![在 PixelCanvas 中编辑月海列车，右侧显示实时预览和色板，底部是动画时间轴](docs/images/main-window.png)

</details>

## 选择导出格式

| 用途 | 格式 | 关键选项 |
| --- | --- | --- |
| 头像、图标、半透明阴影 | PNG | 保留 8 位透明度，支持 1–16 倍最近邻放大 |
| 网页图形、可缩放素材 | SVG | 相邻同色像素合并成矩形 |
| 分享循环动图 | GIF | 可选自动量化或工程色板，沿用每帧时长 |
| 游戏动画 | 精灵表 + JSON | 设置每行帧数，勾选「同时导出帧布局 JSON」 |
| 后期合成 | PNG 序列帧 | 每帧一张图，可复用导出预设 |

**半透明边缘怎么处理？** GIF 只能表示全透明或不透明。需要镂空背景时选「透明阈值」，默认值为 128。已知展示背景时选背景色合成，半透明边缘会与底色混合。需要保留完整 Alpha 时请用 PNG。

导出 `walk.png` 时，配套的 `walk.png.json` 会记录每帧相对贴图左上角的坐标、缩放后的尺寸、顺序、标签和时长。

## 保存与恢复

- **继续编辑**请保存 `.pxproj` 工程。含半透明像素的工程使用 v4，当前版本也能读取 v1–v3。要在旧版中继续编辑，建议保留升级前的原文件。
- **意外关闭后**，启动画布并从恢复列表选择副本。修改过的工程每分钟自动备份一次，配对的 `.undo` 日志每层最多恢复 20 步像素撤销和 20 步重做。
- **跨会话恢复**保留最终帧和图层结构。删除图层、调整帧顺序等结构操作只能在当前会话撤销。

## 连接本地 MCP

在便携包目录运行 `.\generate-mcp-config.ps1`，将生成的 `mcp-config.json` 中的 `pixelcanvas` 配置合并到客户端。可以先试试这条指令：

> 把《月海列车》的工程副本导出成精灵表，每行放 12 帧，同时生成帧布局 JSON。

Windows 上可操作实时画布，通信使用当前用户的命名管道。Linux 和 macOS 可运行核心库和文件级 MCP 工具。详见 [MCP 接入与操作参数](MCP.md)。

## 从源码运行

安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)，在仓库根目录执行以下命令启动 Windows 桌面版。

```powershell
dotnet run --project PixelCanvas/PixelCanvas.csproj -c Release
```

<details>
<summary>构建、测试和源码目录</summary>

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
  - [Editing](PixelCanvas.Core/Editing/) 管理文档、编辑操作与历史记录，[Persistence](PixelCanvas.Core/Persistence/) 负责工程和恢复日志，[Export](PixelCanvas.Core/Export/) 负责导出，[Infrastructure](PixelCanvas.Core/Infrastructure/) 管理设置、路径和更新。
- `PixelCanvas.Mcp/` — 跨平台 stdio MCP 宿主（`net10.0`）
- `PixelCanvas/` — Windows WinForms 桌面界面（`net10.0-windows`）
- `PixelCanvas.Core.Tests/` & `PixelCanvas.Tests/` — xUnit 单元测试、Golden 像素比对、控件事件测试与消息泵冒烟
- `pixelcanvas-plugin/` — Agent 插件清单与技能源码模板（仓库不提交二进制，打包时动态注入）
- `scripts/` — 构建测试（`build-and-test.ps1`）、便携包与插件打包（`package-mcp.ps1`）、跨进程 MCP 冒烟（`verify-mcp-package.ps1`）
- `installer/` — Inno Setup 安装包生成（`build-installer.ps1`）、静默装卸验收（`verify-installer.ps1`）、本地测试证书工具（`new-dev-cert.ps1`）
- `deploy/` — 便携部署包随附说明与脚本模板

</details>

<details>
<summary>更新设置、语言和崩溃报告</summary>

- 用 `PIXELCANVAS_SETTINGS_DIR` 指定设置目录的绝对路径。用 `PIXELCANVAS_LANG` 指定界面语言（`auto`、`zh-CN`、`en`）。

- **更新源**：固定为 `Limak313/PixelCanvas-pb` 的最新正式 Release；仅接受附带 `.sha256` 侧车的安装包，下载完成后先核验 SHA-256 与文件大小。
- **偏好与管理**：默认每 24 小时检查一次。点击窗口右下角状态栏“检查更新”可手动检查，即使当前已是最新版本也会弹出设置窗口，可随时关闭“启动时自动检查更新”、访问 Releases 页面或打开崩溃报告目录；也可通过环境变量 `PIXELCANVAS_DISABLE_UPDATE_CHECK=1` 禁用启动检查。
- **签名者固定（可选）**：设置 `PIXELCANVAS_UPDATE_SIGNER_THUMBPRINT=<40位SHA-1指纹>` 后，安装前会通过 `WinVerifyTrust` 校验 PE Authenticode 签名完整性并比对证书指纹。
- **崩溃报告**：默认仅写入 `%LOCALAPPDATA%\PixelCanvas\CrashReports`（同名 `.json` 与 `.txt`），不采集工程像素、用户名或机器名。仅当显式设置 `PIXELCANVAS_CRASH_ENDPOINT=https://...`（调试时允许本机回环 HTTP）才联网上报；如需鉴权可配置 `PIXELCANVAS_CRASH_TOKEN`。

</details>

<details>
<summary>打包与代码签名</summary>

静默装卸测试会写入当前用户的应用注册信息，建议在没有安装 PixelCanvas 的测试环境运行。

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

</details>

## 参与贡献与安全反馈

- 贡献指南见 [CONTRIBUTING.md](CONTRIBUTING.md)
- 安全策略与漏洞上报见 [SECURITY.md](SECURITY.md)
- 行为准则见 [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)
- 版本变更历史见 [CHANGELOG.md](CHANGELOG.md)

## 许可

基于 [MIT License](LICENSE) 开源。第三方运行时（.NET / WinForms）遵循其各自许可。
