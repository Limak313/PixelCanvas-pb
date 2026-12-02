# PixelCanvas

[简体中文](README.md) | [English](README.en.md)

[![CI](https://github.com/Limak313/PixelCanvas-pb/actions/workflows/ci.yml/badge.svg)](https://github.com/Limak313/PixelCanvas-pb/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/Limak313/PixelCanvas-pb)](https://github.com/Limak313/PixelCanvas-pb/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)

A native Windows desktop pixel-art editor built with C# WinForms on **.NET 10**, paired with a cross-platform `net10.0` core library and local **Model Context Protocol (MCP)** stdio server for AI-assisted pixel art and frame animation workflows.

> **Bilingual UI**: Both the Windows desktop UI and the Inno Setup installer support **English** and **Simplified Chinese** (defaulting to the OS UI language). Click `EN ▾` / `中文 ▾` in the bottom-right status bar to hot-switch languages without restarting, or set `PIXELCANVAS_LANG` (`auto`, `en`, `zh-CN`). The cross-platform Core/MCP packages can also be built and run on Linux and macOS.

## Key Features

- **Canvas & Drawing**: 4×4 to 512×512 (non-square supported), checkerboard transparency, pencil/eraser/eyedropper/bucket fill/linear gradient/line/rectangle/ellipse/selection, independent horizontal & vertical symmetry mirroring.
- **Layers & Frame Animation**: Up to 32 layers and 128 frames, 1–60 FPS playback, drag-and-drop timeline reordering (undoable), and red/blue onion skinning.
- **Zero-Dependency Exporters**: Pure managed encoders for nearest-neighbor **PNG** (1×–16×), merged-rectangle crisp **SVG**, looping **GIF** (auto 255-color quantization or fixed project palette), **Sprite Sheets**, and **PNG Frame Sequences** with reusable export presets.
- **Crash-Safe Editing**: Unified pixel + structural undo/redo timeline with memory budget, `.pxproj` UTF-8 JSON + row-RLE project format, 1-minute autosave recovery with `.undo` journal replay, and privacy-respecting local crash reports.
- **Local MCP Server**: Stdio MCP server communicating with live Windows canvases over `CurrentUserOnly` named pipes (no open network ports). Exposes 8 grouped tools covering 78 actions on Windows, and automatically scopes to file-level `pixelcanvas_project` + `pixelcanvas_tool_info` on Linux/macOS. See [MCP.md](MCP.md) for the full contract.
- **Self-Updater**: Checks [GitHub Releases](https://github.com/Limak313/PixelCanvas-pb/releases) every 24 hours (opt-out supported), verifies `.sha256` sidecars before installation, and supports optional Authenticode integrity + signer thumbprint pinning.

## Screenshots

![Main Window (English UI)](docs/images/main-window-en.png)

![Grid Detail](docs/images/grid-detail.png)

![Demo Animation](docs/images/demo.gif)

## Download & Install (Windows 10+)

Download prebuilt releases from [GitHub Releases](https://github.com/Limak313/PixelCanvas-pb/releases):

- **Installer (Recommended)**: `PixelCanvas-<version>-win-x64-setup.exe` or `win-arm64-setup.exe` (~52 MB, self-contained, per-user install, no admin rights or .NET pre-install required).
- **Portable Slim**: `PixelCanvas-<version>-<rid>-slim.zip` (~1 MB, requires [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)).
- **Portable Self-Contained**: `PixelCanvas-Agent-<version>-<rid>.zip` (includes runtime + MCP server; run `.\generate-mcp-config.ps1` to generate client config).
- **Agent Plugin**: `pixelcanvas-plugin-<version>.zip` (x64 local plugin package).

Verify downloads against `SHA256SUMS.txt` or the per-installer `.sha256` sidecar. Until a trusted CA code-signing certificate is configured, Windows SmartScreen may show an "Unknown publisher" warning on unsigned builds.

## Build & Test from Source

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

### Windows (Full Solution)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-and-test.ps1
```

Or run step-by-step:

```powershell
dotnet format whitespace PixelCanvas.slnx --verify-no-changes
dotnet build PixelCanvas.slnx -c Release -warnaserror
dotnet test PixelCanvas.slnx -c Release --filter "Category!=InteractiveUI"
dotnet run --project PixelCanvas/PixelCanvas.csproj -c Release
```

### Linux / macOS (Headless Core & MCP)

```bash
dotnet build PixelCanvas.Core.Tests/PixelCanvas.Core.Tests.csproj -c Release -warnaserror
dotnet test PixelCanvas.Core.Tests/PixelCanvas.Core.Tests.csproj -c Release
python3 .github/mcp-smoke.py PixelCanvas.Mcp/bin/Release/net10.0/PixelCanvas.Mcp.dll
```

## Packaging & Installer

```powershell
# Build Slim package + Agent plugin zip
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-mcp.ps1

# Build & verify Windows installer (requires Inno Setup 6)
powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\build-installer.ps1 -Rid win-x64
powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\verify-installer.ps1 -Rid win-x64
```

## Contributing & Security

- [CONTRIBUTING.md](CONTRIBUTING.md)
- [SECURITY.md](SECURITY.md)
- [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)
- [CHANGELOG.md](CHANGELOG.md)

## License

Licensed under the [MIT License](LICENSE).
