# Security Policy

## Supported Versions

仅对最新正式发布的 `1.x` 版本提供安全修复：

| Version | Supported |
| :--- | :---: |
| `1.2.x` | Yes |
| `< 1.2.0` | No |

## Security Design Overview

PixelCanvas 在本地桌面与 MCP 集成场景下遵循以下安全边界：
- **本地 IPC 隔离**：MCP 服务通过标准输入输出（stdio）与客户端通信，与运行中画布之间使用 `PipeOptions.CurrentUserOnly` 命名管道，不监听任何 TCP/UDP 网络端口。
- **更新包完整性校验**：自动更新仅访问 `Limak313/PixelCanvas-pb` 的 HTTPS Release API 与资产链接，强制下载并校验 `.sha256` 侧车及文件长度；配置 `PIXELCANVAS_UPDATE_SIGNER_THUMBPRINT` 后额外使用 `WinVerifyTrust` 校验 PE Authenticode 签名完整性与签名者指纹。
- **隐私最小化崩溃报告**：崩溃报告默认只写入本地 `%LOCALAPPDATA%\PixelCanvas\CrashReports`，不采集工程像素、用户名或机器名；仅当显式配置 `PIXELCANVAS_CRASH_ENDPOINT`（仅允许 HTTPS 或本机回环 HTTP）时才发送。
- **输入规模限制**：工程读取（256 MiB）、参考图加载（64 MiB / 33.5M 像素）、MCP 单次管道请求（1 MiB）与导出尺寸均设硬性上限，防止恶意文件耗尽内存。

## Reporting a Vulnerability

如果您发现了安全漏洞（例如管道权限绕过、路径遍历、更新校验绕过或解析器内存安全问题），**请勿直接公开创建 GitHub Issue**。

请通过以下私密渠道反馈：
- 在 GitHub 仓库中使用 [Private Security Advisory](https://github.com/Limak313/PixelCanvas-pb/security/advisories/new) 提交报告。

请在报告中包含复现步骤、受影响版本与潜在影响范围。我们会在收到报告后尽快确认、评估并协调修复与公开披露时间。
