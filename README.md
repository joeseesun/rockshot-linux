<div align="center">

<img src="assets/brand/rockshot-icon-1024.png" width="88" height="88" alt="Rockshot Icon" />

# Rockshot for Linux

**截下来的，复制过的，都找得到。**  
*Everything you captured or copied, one shortcut away — now on Linux (X11 & Wayland).*

<p>
  <a href="https://github.com/joeseesun/rockshot-linux/releases/latest"><img alt="Download Latest Release" src="https://img.shields.io/github/v/release/joeseesun/rockshot-linux?label=Download%20.deb%20%2F%20tar.gz&style=flat-square&color=111827" /></a>
  <a href="https://rockshot.qiaomu.ai/download/#linux"><img alt="Official Website" src="https://img.shields.io/badge/Website-rockshot.qiaomu.ai-111827?style=flat-square" /></a>
  <a href="https://github.com/joeseesun/rockshot-linux/actions/workflows/ci.yml"><img alt="Ubuntu CI" src="https://img.shields.io/github/actions/workflow/status/joeseesun/rockshot-linux/ci.yml?label=Ubuntu%20Xvfb%20CI&style=flat-square" /></a>
  <a href="LICENSE"><img alt="BSD-3-Clause" src="https://img.shields.io/badge/License-BSD--3--Clause-475569?style=flat-square" /></a>
</p>

</div>

---

## Download (v0.6.15)

| Package | Arch | Size | Download |
| :--- | :--- | :--- | :--- |
| Debian / Ubuntu `.deb` | `x86_64` (`amd64`) | ~55 MB | [rockshot_0.6.15_amd64.deb](https://github.com/joeseesun/rockshot-linux/releases/download/v0.6.15/rockshot_0.6.15_amd64.deb) |
| Debian / Ubuntu `.deb` | `arm64` (`aarch64`) | ~53 MB | [rockshot_0.6.15_arm64.deb](https://github.com/joeseesun/rockshot-linux/releases/download/v0.6.15/rockshot_0.6.15_arm64.deb) |
| Portable `.tar.gz` | `x86_64` | ~69 MB | [rockshot-0.6.15-linux-x64.tar.gz](https://github.com/joeseesun/rockshot-linux/releases/download/v0.6.15/rockshot-0.6.15-linux-x64.tar.gz) |
| Portable `.tar.gz` | `arm64` | ~67 MB | [rockshot-0.6.15-linux-arm64.tar.gz](https://github.com/joeseesun/rockshot-linux/releases/download/v0.6.15/rockshot-0.6.15-linux-arm64.tar.gz) |
| Checksums | — | — | [SHA256SUMS.txt](https://github.com/joeseesun/rockshot-linux/releases/download/v0.6.15/SHA256SUMS.txt) |

### Quick Install (Ubuntu / Debian)
```bash
curl -LO https://github.com/joeseesun/rockshot-linux/releases/download/v0.6.15/rockshot_0.6.15_amd64.deb
sudo apt install ./rockshot_0.6.15_amd64.deb
```

Optional runtime tools for full X11/Wayland capture, offline OCR, and screen recording:
```bash
# X11
sudo apt install xclip scrot xdotool tesseract-ocr tesseract-ocr-chi-sim ffmpeg libnotify-bin

# Wayland (wlroots / KDE / GNOME)
sudo apt install wl-clipboard grim wf-recorder tesseract-ocr tesseract-ocr-chi-sim ffmpeg libnotify-bin
```

---

## Highlights (v0.6.15)
- **Unified Super Pin In-Place Annotation**: Press `A` (or click the pen button) on any pinned screenshot to open an attached floating toolbar reusing the main `AnnotateDocument`, `AnnotateRenderer`, and `AnnotateTextHandles` engine—including inline multiline `TextBox` with open-source CJK fonts, selection drag-move and text handle resize, shapes, curved arrows, pen/highlighter, real mosaic/blur/skeleton/solid redaction, spotlight, counters, undo/redo, and `Ctrl+E` handoff to the full editor—stored non-destructively beneath border beautify.
- **Persisted Annotation Tool Defaults**: Stroke width, color, dash pattern, corner radius, blur intensity & style, font size, and arrow curve now persist across sessions in `config.toml` `[annotate]`, updating on toolbar changes and mouse-wheel adjustments with blur intensity isolated from stroke width.
- **Freeze & Deadlock Fixes**: No more exit-time deadlock, 64KB pipe stalls during `ffmpeg`/`wf-recorder` recording, corrupted MP4s when stopping Wayland recordings (graceful `SIGINT` finalize), per-frame PNG round-trips while dragging annotations on 4K images, or unguarded concurrent X11 hotkey access; capture re-entry is guarded, OCR and secret storage run off the UI thread, clipboard search is debounced, and the annotate beautify sidebar opens by default (`annotate.show_sidebar_on_open = true`).
- **Dual-Layer Mouse-Wheel Parameter Adjust & 4-Edge Text Box Resize**: Scroll directly over annotations (or pre-adjust tool defaults) to step stroke width, corner radius, blur intensity, spotlight opacity, counter size, font size, zoom, and watermark opacity; hold `Alt` or scroll horizontally for secondary corner radius/rotation with a transient cursor HUD (`annotate.scroll_wheel_adjust_enabled`). Text boxes now support dragging top/bottom edges for explicit min-height and left/right edges for wrapping width without corner-handle overlap.
- **Adaptive Compact Annotate Editor, Remembered Backdrop Color & Resize Cursors**: Annotate opens sized compactly to the capture with a collapsible right inspector (`annotate.show_sidebar_on_open`), remembers your last non-white solid backdrop color (`annotate.last_solid_color`), and displays corner/edge 8-way resize cursors along selection overlays (`capture.screenshot.area_selection_style` TOML parity).
- **Backdrop Studio 2.0**: Upgraded screenshot beautification with 4 backdrop sources (Gradient, 8 procedural Studio Patterns, custom Wallpaper with Fill/Fit/Tile + blur + dim, Solid presets), 5 natural Lighting overlays (Window, Foliage, Blinds, Beam, Prism), 8 social/desktop Aspect Ratios (`Auto`, `16:9`, `4:3`, `1:1`, `3:4`, `9:16`, `1.91:1`, `2.35:1`), concentric edge-aware Inset, Window titlebar chrome, and Ambient tinted shadows.
- **Self-Capture Toggle (`include_rockshot`)**: Settings toggle and `capture.screenshot.include_rockshot` TOML key to include Rockshot's own UI windows in captures when documenting Rockshot itself.
- **Unified Collapsible Dual-Pane OCR & Translation Comparison Window**: Shared persisted left screenshot preview toggle (`comparison_window_shows_image_pane`) with zoomable original capture preview beside the editable OCR transcript (`Ctrl+Shift+2`) or Bob-style multi-service translation card (`Ctrl+Shift+1`). Clicking Translate (`Ctrl+T`) in OCR hands off both text and screenshot image in-place; collapsing returns smoothly to compact width while text-only translation stays compact.
- **Custom API Translation Prompt-Leak Hardening (#9)**: Structured `system` + `<text>...</text>` delimiter separation for OpenAI-compatible & Anthropic endpoints, wrapper-tag stripping, and automatic prompt-leak detection with minimal direct-prompt recovery retry.
- **Capture & Scrolling Capture HUD**: Fullscreen, frozen-screen area selection (bottom-center frosted mode pill `Region / Window A / Refreeze F`, `A` or pre-drag `Space` to toggle Region ⇄ Window mode, `F` to re-freeze in place, dual-contrast crosshair + 8× pixel magnifier), active window snap, delayed capture, and auto-starting Scrolling Capture with a high-contrast dark capsule HUD (`[Auto Scroll] | [Cancel] [Finish & Annotate] [Done]`), live pixel height readout, and safe interior scroll targeting.
- **Annotate**: Unified SkiaSharp engine with all vector tools (`V R F O A L P H T N B S C M U`), Snipaste/WeChat copy shortcuts (`Ctrl+C` composite copy with inline feedback, `Enter`/`Ctrl+Enter` copy & close when idle, guarded against text editing/crop/modal dialogs), bundled open-source CJK fonts (LXGW WenKai, Noto Serif SC, Noto Sans SC, SmileySans), curved/tapered arrows, mosaic/blur/skeleton/solid redaction, auto sensitive data redaction, in-place text edit (`Ctrl+Shift+E`), rotate/flip, image adjust & filters, gradient backdrops + window chrome, and 8-preset 3D Mockup.
- **Composer Studio**: Stitch, Before/After Compare, Bento layouts, Step Flow, and zero-line-break Smart Long-Image Slicer.
- **Clipboard Library**: Unified clipboard + capture feed, 7 clip kinds, file families, SHA-256 dedup, **first-class screenshot & capture tag editing and `#tag` filtering (`captureTag` schema v2)**, slash smart search (`/shot /code /color /fav /today #tag`), privacy guards & password manager exclusion, 12 text transforms, Copy for AI / Markdown, and FIFO/LIFO Paste Stack.
- **Super Pin, Recording & Cloud Share**: Borderless topmost Pin windows (`25%–400%`, pixel grid, instant OCR, right-edge Pin Shelf), FFmpeg/PipeWire MP4 & streaming GIF recording with muted-mic & discard guards, and Cloud Share (S3/R2 SigV4, WebDAV, Imgbb, Custom HTTP).
- **X11 & Wayland Ready**: Native X11 global hotkeys, window snap, and auto-paste; Wayland sessions support `grim`/`wl-clipboard`/`wf-recorder` and one-click CLI shortcut binding (`rockshot capture area`, `rockshot open clipboard`, etc.) in GNOME / KDE / Hyprland settings.

## Build from Source
```bash
dotnet test tests/Rockshot.Core.Tests -c Release
chmod +x packaging/build-deb.sh packaging/install.sh
./packaging/build-deb.sh amd64
```

## Companion Editions
- **macOS (Primary)**: [joeseesun/rockshot](https://github.com/joeseesun/rockshot)
- **Windows 10/11**: [joeseesun/rockshot-windows](https://github.com/joeseesun/rockshot-windows)
- **Website**: [rockshot.qiaomu.ai](https://rockshot.qiaomu.ai)
