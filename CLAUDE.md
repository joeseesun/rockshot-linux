# Rockshot for Linux - 截图管理、标注、翻译与剪贴板合一的 Linux 桌面工具
.NET 10 + Avalonia UI 11.2.5 (Fluent) + SkiaSharp 2.88.9 + Microsoft.Data.Sqlite 11.0.0 + Tomlyn 2.11.1 + ZXing.Net 0.16.11 + xunit 2.9.3

跨平台契约位于 `rockshot-macos/docs/spec/CROSS_PLATFORM.md`，Linux 功能对照表位于 `rockshot-macos/docs/spec/LINUX_PARITY.md`。

<directory>
src/Rockshot.Core/ - 纯 .NET 10 逻辑层，零平台依赖（Clips, Storage, Config, Capture, Input, Text, Ocr, Privacy, Media, Translate, Annotate, Composer, Pin, Platform, Cloud）
src/Rockshot.Linux/ - Linux 平台抽象层：X11/Wayland 截屏、X11 全局热键、Unix Socket 单实例 IPC、Secret Service 凭据、XDG 集成、Tesseract/ZXing OCR、FFmpeg/PipeWire 录屏、云分享
src/Rockshot.App/ - Avalonia 11 桌面应用：托盘、双对比准星选区覆盖层、SkiaSharp 标注编辑器、3D Mockup、拼图与长图切片工作室、剪贴板融合面板、粘贴栈、超级钉图与暂存架、Bob 式翻译窗、录屏控制与防翻车护栏、7 页设置与 --selftest
tests/Rockshot.Core.Tests/ - Core + Linux 平台层单测与界面文案覆盖扫描
packaging/ - .desktop、build-deb.sh、build-appimage.sh、install.sh
.github/workflows/ - ci.yml（ubuntu-latest + xvfb-run 真机自检与 .deb 构建）、release.yml（打 v* 标签自动发版）
</directory>

<config>
Rockshot.slnx - 解决方案（Core / Linux / App / Core.Tests）
Directory.Build.props - 统一版本号 0.6.2、LangVersion、Nullable
assets/fonts/ - 随包开源中文字体（霞鹜文楷 > 思源宋体 > 思源黑体 > 得意黑 > JetBrains Mono > Caveat）
</config>

开发约定：
- 依赖方向：`App → Linux → Core`。所有业务规则放 Core 并补单测，平台命令与原生调用隔离在 Linux 层。
- 路径遵循 XDG：数据 `$XDG_DATA_HOME/Rockshot`（默认 `~/.local/share/Rockshot`），配置 `$XDG_CONFIG_HOME/rockshot/config.toml`（默认 `~/.config/rockshot/config.toml`）；环境变量 `ROCKSHOT_DATA_DIR` / `ROCKSHOT_CONFIG` 供测试与自检隔离。
- CI 真机验收：`ubuntu-latest` 下以 `xvfb-run` 运行 `rockshot --selftest <dir>`，产出每个窗口 PNG、导出结果 PNG 与 `results.json`。
