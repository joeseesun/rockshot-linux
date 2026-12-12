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

## Download (v0.6.7)

| Package | Arch | Size | Download |
| :--- | :--- | :--- | :--- |
| Debian / Ubuntu `.deb` | `x86_64` (`amd64`) | ~55 MB | [rockshot_0.6.7_amd64.deb](https://github.com/joeseesun/rockshot-linux/releases/download/v0.6.7/rockshot_0.6.7_amd64.deb) |
| Debian / Ubuntu `.deb` | `arm64` (`aarch64`) | ~53 MB | [rockshot_0.6.7_arm64.deb](https://github.com/joeseesun/rockshot-linux/releases/download/v0.6.7/rockshot_0.6.7_arm64.deb) |
| Portable `.tar.gz` | `x86_64` | ~69 MB | [rockshot-0.6.7-linux-x64.tar.gz](https://github.com/joeseesun/rockshot-linux/releases/download/v0.6.7/rockshot-0.6.7-linux-x64.tar.gz) |
| Portable `.tar.gz` | `arm64` | ~67 MB | [rockshot-0.6.7-linux-arm64.tar.gz](https://github.com/joeseesun/rockshot-linux/releases/download/v0.6.7/rockshot-0.6.7-linux-arm64.tar.gz) |
| Checksums | — | — | [SHA256SUMS.txt](https://github.com/joeseesun/rockshot-linux/releases/download/v0.6.7/SHA256SUMS.txt) |

### Quick Install (Ubuntu / Debian)
```bash
curl -LO https://github.com/joeseesun/rockshot-linux/releases/download/v0.6.7/rockshot_0.6.7_amd64.deb
sudo apt install ./rockshot_0.6.7_amd64.deb
```

Optional runtime tools for full X11/Wayland capture, offline OCR, and screen recording:
```bash
# X11
sudo apt install xclip scrot xdotool tesseract-ocr tesseract-ocr-chi-sim ffmpeg libnotify-bin

# Wayland (wlroots / KDE / GNOME)
sudo apt install wl-clipboard grim wf-recorder tesseract-ocr tesseract-ocr-chi-sim ffmpeg libnotify-bin
```

---

## Highlights
- **Capture**: Fullscreen, frozen-screen area selection (bottom-center frosted mode pill `Region / Window A / Refreeze F`, `A` or pre-drag `Space` to toggle Region ⇄ Window mode, `F` to re-freeze the current frame in place, dual-contrast crosshair + 8× pixel magnifier with `C`/`X`/`Space`/`T` + rotating contextual shortcut tips), active window snap, delayed capture, scrolling capture, color picker, screen measure.
- **Annotate**: Unified SkiaSharp engine with all vector tools (`V R F O A L P H T N B S C M U`), bundled open-source CJK fonts (LXGW WenKai, Noto Serif SC, Noto Sans SC, SmileySans), curved/tapered arrows, mosaic/blur/skeleton/solid redaction, auto sensitive data redaction, in-place text edit (`Ctrl+Shift+E`), rotate/flip, image adjust & filters, gradient backdrops + window chrome, and 8-preset 3D Mockup.
- **Composer Studio**: Stitch, Before/After Compare, Bento layouts, Step Flow, and zero-line-break Smart Long-Image Slicer.
- **OCR Editable Result Window (`Ctrl+Shift+2`) & Bob-Style Translate (`Ctrl+Shift+1`)**: Configurable post-OCR delivery (`[capture.ocr]` Direct Copy vs Editable Result Window with optional auto-copy and `Alt`-release single-shot flip), supporting local edits, line-break merging (`Ctrl+Shift+J`), selection-aware copy (`Ctrl+Enter`), in-card table/code/link pills, and `Ctrl+T` in-place handoff to the 0ms recognizing Bob-style translation card (Free Google + relay fallback, Bilibili Index-Translate 35B, OpenAI/Anthropic/Gemini/local AI live probe, PKCE S256 browser OAuth, and Neural TTS).
- **Clipboard Library**: Unified clipboard + capture feed, 7 clip kinds, file families, SHA-256 dedup, slash smart search (`/shot /code /color /fav /today`), privacy guards & password manager exclusion, 12 text transforms, Copy for AI / Markdown, and FIFO/LIFO Paste Stack.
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
