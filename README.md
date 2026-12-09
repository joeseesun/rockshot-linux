# Rockshot for Linux

Screenshot, SkiaSharp annotation, offline OCR, Bob-style screenshot translation, composer studio, screen recording, and unified clipboard library for Linux (X11 & Wayland).

## Highlights
- **Capture**: Fullscreen, frozen-screen area selection (dual-contrast crosshair + 8× pixel magnifier with `C`/`X`/`Space`/`T`), active window snap, delayed capture, scrolling capture, color picker, screen measure.
- **Annotate**: Unified SkiaSharp engine with all vector tools (`V R F O A L P H T N B S C M U`), bundled open-source CJK fonts (LXGW WenKai, Noto Serif SC, Noto Sans SC, SmileySans), curved/tapered arrows, mosaic/blur/skeleton/solid redaction, auto sensitive data redaction, in-place text edit (`Ctrl+Shift+E`), rotate/flip, image adjust & filters, gradient backdrops + window chrome, and 8-preset 3D Mockup.
- **Composer Studio**: Stitch, Before/After Compare, Bento layouts, Step Flow, and zero-line-break Smart Long-Image Slicer.
- **Bob-Style Translate & AI Ecosystem**: Free Google + relay fallback, Bilibili Index-Translate 35B, OpenAI/Anthropic/Gemini/local AI (Magpie, Ollama, LM Studio, MLX, vLLM) live probe, PKCE S256 browser OAuth (TokenDance, OpenRouter, Codex, ChatGPT), and Neural TTS.
- **Clipboard Library**: Unified clipboard + capture feed, 7 clip kinds, file families, SHA-256 dedup, slash smart search (`/shot /code /color /fav /today`), privacy guards & password manager exclusion, 12 text transforms, Copy for AI / Markdown, and FIFO/LIFO Paste Stack.
- **Super Pin, Recording & Cloud Share**: Borderless topmost Pin windows (`25%–400%`, pixel grid, instant OCR, right-edge Pin Shelf), FFmpeg/PipeWire MP4 & streaming GIF recording with muted-mic & discard guards, and Cloud Share (S3/R2 SigV4, WebDAV, Imgbb, Custom HTTP).

## Build & Run
```bash
dotnet test tests/Rockshot.Core.Tests -c Release
dotnet publish src/Rockshot.App/Rockshot.App.csproj -c Release -r linux-x64 --self-contained true -o publish/linux-x64
./publish/linux-x64/rockshot --selftest ./selftest
```

## Packaging
```bash
chmod +x packaging/build-deb.sh packaging/build-appimage.sh packaging/install.sh
./packaging/build-deb.sh amd64
```
