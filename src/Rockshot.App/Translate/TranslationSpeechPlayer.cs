/**
 * [INPUT]: 依赖 Translate/TranslationService、Rockshot.Linux.ProcessRunner、Rockshot.Core.Translate.TranslationText
 * [OUTPUT]: TranslationSpeechPlayer（优先 Google Neural TTS MP3 流播放，离线/缺播放器回退 espeak-ng/spd-say）
 * [POS]: 截图翻译悬浮窗自然语音朗读器。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Translate;
using Rockshot.Linux;

namespace Rockshot.App.Translate;

internal static class TranslationSpeechPlayer
{
    public static async Task SpeakAsync(string text, string langCode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var chunk = TranslationText.Chunk(text, 180).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(chunk)) return;

        try
        {
            var mp3 = await TranslationService.DownloadGoogleTtsMp3Async(chunk, langCode, ct);
            var tmp = Path.Combine(Path.GetTempPath(), $"rockshot-tts-{Guid.NewGuid():N}.mp3");
            try
            {
                await File.WriteAllBytesAsync(tmp, mp3, ct);
                if (ProcessRunner.Has("ffplay"))
                {
                    await ProcessRunner.RunAsync("ffplay", ["-nodisp", "-autoexit", "-loglevel", "quiet", tmp], 15_000, ct: ct);
                    return;
                }
                if (ProcessRunner.Has("mpv"))
                {
                    await ProcessRunner.RunAsync("mpv", ["--no-video", "--really-quiet", tmp], 15_000, ct: ct);
                    return;
                }
                if (ProcessRunner.Has("mpg123"))
                {
                    await ProcessRunner.RunAsync("mpg123", ["-q", tmp], 15_000, ct: ct);
                    return;
                }
                if (OperatingSystem.IsMacOS() && ProcessRunner.Has("afplay"))
                {
                    await ProcessRunner.RunAsync("afplay", [tmp], 15_000, ct: ct);
                    return;
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
        catch { }

        // 本地离线语音回退
        if (ProcessRunner.Has("espeak-ng"))
            await ProcessRunner.RunAsync("espeak-ng", [chunk], 10_000, ct: ct);
        else if (ProcessRunner.Has("spd-say"))
            await ProcessRunner.RunAsync("spd-say", [chunk], 10_000, ct: ct);
    }
}
