# PixelCanvas

[简体中文](../README.md) | [English](README.en.md)

[![CI](https://github.com/Limak313/PixelCanvas-pb/actions/workflows/ci.yml/badge.svg)](https://github.com/Limak313/PixelCanvas-pb/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/Limak313/PixelCanvas-pb)](https://github.com/Limak313/PixelCanvas-pb/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](../LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)

**Draw pixel art, animate it frame by frame and export game-ready sprites on Windows.**

[Download for Windows](https://github.com/Limak313/PixelCanvas-pb/releases/latest) · [Explore the animation](#moonlit-express) · [Choose an export](#choose-an-export) · [MCP tools](MCP.md) · [Build from source](#build-from-source)

<p align="center">
  <img src="images/demo.gif" width="448" alt="A red train crosses a moonlit bay as shooting stars streak past and cherry petals drift over the water">
  <br>
  <strong>Moonlit Express</strong> · 96 frames · 7 layers · 7.68 s
  <br>
  <a href="examples/moon-train.pxproj?raw=true">Download the editable PixelCanvas project</a> · <a href="images/main-window-en.png">View the editor</a>
</p>

> This guide covers `main`. The [v1.2.0 release](https://github.com/Limak313/PixelCanvas-pb/releases/tag/v1.2.0) predates the latest changes. Build from source for full 8-bit alpha, both GIF transparency modes and the updated recovery workflow.

## Install on Windows

Open **Assets** on the [latest release](https://github.com/Limak313/PixelCanvas-pb/releases/latest). For Windows 10 or later, choose the installer ending in **`win-x64-setup.exe`** on most PCs or **`win-arm64-setup.exe`** on Windows on Arm.

| Package | File | Requirements |
| --- | --- | --- |
| Desktop installer | `PixelCanvas-…-setup.exe` | Includes the runtime and installs for the current user without admin rights |
| Portable editor and MCP server | `PixelCanvas-Agent-….zip` | Extract and run `launch-canvas.cmd` |
| Slim portable editor | `PixelCanvas-…-slim.zip` | Requires the matching [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) |
| Local agent plugin | `pixelcanvas-plugin-….zip` | Windows x64, see the [plugin directory](../build/plugin/) |

Compare the output of `Get-FileHash -Algorithm SHA256 <path>` with `SHA256SUMS.txt` on the release page. Save your work and close the editor before upgrading.

## Moonlit Express

[Download the project](examples/moon-train.pxproj?raw=true) and open it in a build from `main`. Press **Play**, then pause and step through the timeline. The scene is **224 × 128 pixels**. Each frame lasts **80 ms**.

1. **Follow the train.** Compare frames 1 and 2. The train moves four pixels to the right while the bridge stays fixed. Compare frame 96 with frame 1 to see the same step across the loop.
2. **Find the reflections.** On frame 1, hide `Train`. The warm streaks below the windows remain on `Sea`. Toggle the bridge to see how the arches frame the water.
3. **Study the depth.** Jump to frame 48 for a clear view of the bay. Toggle `Petals` and `Cherry blossoms` to separate the moving petals from the branches.
4. **Try a variation.** Save a copy, select `Train` and recolor a window on the current frame. Preview the flash and export at 2× for a 448 × 256 GIF.

<details>
<summary>Shortcuts, drawing tools and canvas limits</summary>

- Press `B` for pencil, `E` for eraser, `I` for eyedropper, `G` for fill or `D` for gradient. Right-click to sample a color. Hold `Shift` to constrain shapes or press `U` to toggle solid fill.
- Use horizontal and vertical symmetry, rotate or flip selections, and scale with nearest-neighbor sampling. Reference images stay out of exports. Use the built-in DB32 palette or import `.pxpal`, `.hex` and `.gpl` files.
- New canvases allow 4–512 pixels per side. Resize to 1–1024 pixels per side and choose one of nine anchors across all frames and layers.
- Work with up to 32 layers and 128 frames at 1–60 FPS, subject to a combined limit of 22 million layer pixels.
- Press `F1` for shortcuts, `F2` for status or `F11` for immersive mode. Switch between English and Simplified Chinese in the bottom-right corner.

![Moonlit Express in PixelCanvas with the live preview, palette and timeline visible](images/main-window-en.png)

</details>

## Choose an export

| Goal | Format | What you get |
| --- | --- | --- |
| Icons and translucent shadows | PNG | 8-bit alpha with 1×–16× nearest-neighbor scaling |
| Scalable artwork | SVG | Adjacent pixels of the same color merged into rectangles |
| Share a loop | GIF | Per-frame timing with automatic quantization or the project palette |
| Game animation | Sprite sheet + JSON | Custom column count and optional layout metadata |
| Compositing | PNG sequence | One image per frame and reusable presets |

**For GIF edges**, choose an alpha threshold (default 128) for a transparent cutout, or composite against a background color for a known backdrop. GIF only supports fully transparent or opaque pixels. Choose PNG to keep partial alpha.

With layout JSON enabled, `walk.png` comes with `walk.png.json`. It records each frame’s coordinates from the top left, scaled dimensions, order, tag and duration.

## Save and recover

Save a `.pxproj` to keep editing. Projects with partial alpha use v4. The editor also reads v1–v3. Keep a copy of the original if you plan to use an older editor.

Modified projects are backed up every minute. After an interruption, pick a backup at startup. Its matching `.undo` journal restores up to 20 pixel undo and 20 redo steps per layer. Recovery retains the final layer and frame structure. Structural edits can only be undone in the original session.

## Connect an MCP client

Run `.\generate-mcp-config.ps1` in the portable package and merge the `pixelcanvas` entry from `mcp-config.json` into your client. Try asking it to export frames from a copy of Moonlit Express as a sprite sheet.

On Windows the local stdio server connects to live canvases through current-user named pipes. Linux and macOS support file-based project tools and exports. See the [MCP reference](MCP.md).

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). From the repository root on Windows, run

```powershell
dotnet run --project src/PixelCanvas/PixelCanvas.csproj -c Release
```

<details>
<summary>Testing and packaging</summary>

### Windows (Full Solution)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\build-and-test.ps1
```

Or run step-by-step:

```powershell
dotnet format whitespace PixelCanvas.slnx --verify-no-changes
dotnet build PixelCanvas.slnx -c Release -warnaserror
dotnet test PixelCanvas.slnx -c Release --filter "Category!=InteractiveUI"
dotnet run --project src/PixelCanvas/PixelCanvas.csproj -c Release
```

### Linux / macOS (Headless Core & MCP)

```bash
dotnet build tests/PixelCanvas.Core.Tests/PixelCanvas.Core.Tests.csproj -c Release -warnaserror
dotnet test tests/PixelCanvas.Core.Tests/PixelCanvas.Core.Tests.csproj -c Release
python3 .github/mcp-smoke.py src/PixelCanvas.Mcp/bin/Release/net10.0/PixelCanvas.Mcp.dll
```

### Packaging and installer

Run the install and uninstall check in a test profile without an existing PixelCanvas installation.

```powershell
# Build Slim package + Agent plugin zip
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\package-mcp.ps1

# Build & verify Windows installer (requires Inno Setup 6)
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\installer\build-installer.ps1 -Rid win-x64
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\installer\verify-installer.ps1 -Rid win-x64
```

</details>

## Repository layout

[Source](../src/) · [Tests](../tests/) · [Build and packaging](../build/) · [Documentation](./) · [GitHub workflows](../.github/workflows/)

## Contributing & Security

- [CONTRIBUTING.md](../.github/CONTRIBUTING.md)
- [SECURITY.md](../.github/SECURITY.md)
- [CODE_OF_CONDUCT.md](../.github/CODE_OF_CONDUCT.md)
- [CHANGELOG.md](CHANGELOG.md)

## License

Licensed under the [MIT License](../LICENSE).
