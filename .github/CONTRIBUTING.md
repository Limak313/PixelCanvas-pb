# Contributing to PixelCanvas

感谢您对 PixelCanvas 的关注！欢迎提交 Issue、文档改进与 Pull Request。

## 开发环境要求

- **.NET 10 SDK**（Windows / Linux / macOS）
- 桌面 UI 调试与全量测试需要 **Windows 10/11**
- 本地构建安装包需要 **Inno Setup 6**（`winget install JRSoftware.InnoSetup`）

## 本地开发与验证

提交 PR 前，请确保以下命令全部通过：

```powershell
# 1. 代码空白与格式检查
dotnet format whitespace PixelCanvas.slnx --verify-no-changes

# 2. Release 严格构建（警告视为错误）
dotnet build PixelCanvas.slnx -c Release -warnaserror

# 3. 全量无头测试（Core + Windows）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\build-and-test.ps1
```

在 Linux/macOS 上仅开发核心库或无头 MCP 时：

```bash
dotnet build tests/PixelCanvas.Core.Tests/PixelCanvas.Core.Tests.csproj -c Release -warnaserror
dotnet test tests/PixelCanvas.Core.Tests/PixelCanvas.Core.Tests.csproj -c Release
python3 .github/mcp-smoke.py src/PixelCanvas.Mcp/bin/Release/net10.0/PixelCanvas.Mcp.dll
```

## 架构约束

- **`PixelCanvas.Core` 与 `PixelCanvas.Mcp` 必须保持纯 `net10.0`**，不得引入 `System.Drawing`、WinForms 或 Windows 专属强依赖，确保 Linux CI 持续通过。
- **仓库不提交编译产物与私钥**：请勿将 `.exe`、`.dll`、`.zip`、`.pfx`、`.cer` 或本地路径配置提交到 Git。插件二进制由 `build/package-mcp.ps1` 动态组装。
- **测试要求**：修复 Bug 或新增功能请同步补充 xUnit 回归测试，确保覆盖率不低于 CI 门禁（行 ≥ 55%、分支 ≥ 38%）。
- **文档同步**：修改 MCP 工具契约、导出行为、脚本参数或版本号时，请同步更新 `docs/MCP.md`、`README.md` / `docs/README.en.md` 与 `docs/CHANGELOG.md`。

## 提交规范

推荐使用简洁的 Conventional Commits 或清晰动词短语，例如：
- `feat: add custom palette import`
- `fix: reset crash handler lock on non-fatal exceptions`
- `docs: update MCP export path specification`
