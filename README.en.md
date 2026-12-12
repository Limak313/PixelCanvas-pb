# PixelCanvas

[简体中文](README.md) | [English](README.en.md)

[![CI](https://github.com/Limak313/PixelCanvas-pb/actions/workflows/ci.yml/badge.svg)](https://github.com/Limak313/PixelCanvas-pb/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/Limak313/PixelCanvas-pb)](https://github.com/Limak313/PixelCanvas-pb/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)

**Draw a pixel portrait on Windows, give it a blink, then export a looping GIF or a sprite sheet for your game.**

[Download for Windows](https://github.com/Limak313/PixelCanvas-pb/releases/latest) · [Animate a blink](#animate-a-blink) · [Choose an export](#choose-an-export) · [MCP tools](MCP.md) · [Build from source](#build-from-source)

| Canvas and timeline | Five-frame loop |
| :---: | :---: |
| [![PixelCanvas editor with the tools, layers and timeline visible](docs/images/main-window-en.png)](docs/images/main-window-en.png) | ![Animated blink](docs/images/demo.gif) |

> This guide covers `main`. The [v1.2.0 release](https://github.com/Limak313/PixelCanvas-pb/releases/tag/v1.2.0) predates the latest changes. Build from source for full 8-bit alpha, both GIF transparency modes and the updated recovery workflow.

## Install on Windows

Open **Assets** on the [latest release](https://github.com/Limak313/PixelCanvas-pb/releases/latest). For Windows 10 or later, choose the installer ending in **`win-x64-setup.exe`** on most PCs or **`win-arm64-setup.exe`** on Windows on Arm.

| Package | File | Requirements |
| --- | --- | --- |
| Desktop installer | `PixelCanvas-…-setup.exe` | Includes the runtime and installs for the current user without admin rights |
| Portable editor and MCP server | `PixelCanvas-Agent-….zip` | Extract and run `launch-canvas.cmd` |
| Slim portable editor | `PixelCanvas-…-slim.zip` | Requires the matching [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) |
| Local agent plugin | `pixelcanvas-plugin-….zip` | Windows x64, see the [plugin directory](pixelcanvas-plugin/) |

Compare the output of `Get-FileHash -Algorithm SHA256 <path>` with `SHA256SUMS.txt` on the release page. Save your work and close the editor before upgrading.

## Animate a blink

1. **Draw open eyes.** Press `B` for the pencil and draw a face on the default 32×32 canvas. Put the eyes on a separate layer.
2. **Close the eyes.** Click **Copy** on the timeline. Draw the eyes half as tall. Copy again and draw a horizontal line for each closed eye. Onion skinning helps keep the eyes aligned.
3. **Reopen them.** Copy the half-closed frame and drag the copy after the closed frame. Playback loops back to the open eyes.
4. **Set the rhythm.** In **Frame Details**, override the project frame rate. Try 800 ms for the open eyes and 80 ms for each of the other three frames. Press **Play**, then save a `.pxproj` project.
5. **Export** a GIF to share the animation or a sprite sheet to use in a game.

<details>
<summary>Shortcuts, drawing tools and canvas limits</summary>

- Press `B` for pencil, `E` for eraser, `I` for eyedropper, `G` for fill or `D` for gradient. Right-click to sample a color. Hold `Shift` to constrain shapes or press `U` to toggle solid fill.
- Use horizontal and vertical symmetry, rotate or flip selections, and scale with nearest-neighbor sampling. Reference images stay out of exports. Use the built-in DB32 palette or import `.pxpal`, `.hex` and `.gpl` files.
- New canvases allow 4–512 pixels per side. Resize to 1–1024 pixels per side and choose one of nine anchors across all frames and layers.
- Work with up to 32 layers and 128 frames at 1–60 FPS, subject to a combined limit of 22 million layer pixels.
- Press `F1` for shortcuts, `F2` for status or `F11` for immersive mode. Switch between English and Simplified Chinese in the bottom-right corner.

![Pixel grid detail](docs/images/grid-detail.png)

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

Run `.\generate-mcp-config.ps1` in the portable package and merge the `pixelcanvas` entry from `mcp-config.json` into your client. Try asking it to draw a face on two layers and export a blinking animation.

On Windows the local stdio server connects to live canvases through current-user named pipes. Linux and macOS support file-based project tools and exports. See the [MCP reference](MCP.md).

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). From the repository root on Windows, run

```powershell
dotnet run --project PixelCanvas/PixelCanvas.csproj -c Release
```

<details>
<summary>Testing and packaging</summary>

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

### Packaging and installer

Run the install and uninstall check in a test profile without an existing PixelCanvas installation.

```powershell
# Build Slim package + Agent plugin zip
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-mcp.ps1

# Build & verify Windows installer (requires Inno Setup 6)
powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\build-installer.ps1 -Rid win-x64
powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\verify-installer.ps1 -Rid win-x64
```

</details>

## Contributing & Security

- [CONTRIBUTING.md](CONTRIBUTING.md)
- [SECURITY.md](SECURITY.md)
- [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)
- [CHANGELOG.md](CHANGELOG.md)

## License

Licensed under the [MIT License](LICENSE).
