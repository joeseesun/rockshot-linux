/**
 * [INPUT]: 依赖 Infrastructure/Strings（文案表）、System.Globalization
 * [OUTPUT]: L10n（T 取文案、SetLanguage 切换 en / zh-Hans / system、IsChinese）
 * [POS]: 全应用唯一界面文案出口。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Globalization;

namespace Rockshot.App.Infrastructure;

internal static class L10n
{
    private static Dictionary<string, string> current = Strings.Zh;

    public static bool IsChinese { get; private set; } = true;

    public static void SetLanguage(string language)
    {
        IsChinese = language switch
        {
            "en" => false,
            "zh-Hans" or "zh" => true,
            _ => CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase),
        };
        current = IsChinese ? Strings.Zh : Strings.En;
    }

    public static string T(string key) =>
        current.TryGetValue(key, out var v) ? v : key;
}
