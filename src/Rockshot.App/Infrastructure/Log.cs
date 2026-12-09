/**
 * [INPUT]: 依赖 Rockshot.Core.Storage.AppPaths.LogsDir
 * [OUTPUT]: Log（Info / Warn / Error，按天滚动 14 天保留）
 * [POS]: 应用层唯一日志出口。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.App.Infrastructure;

internal static class Log
{
    private static readonly Lock Gate = new();
    private static string? dir;

    public static void Initialize(string logsDir)
    {
        dir = logsDir;
        Directory.CreateDirectory(logsDir);
        foreach (var f in Directory.EnumerateFiles(logsDir, "rockshot-*.log"))
            if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14)) TryDelete(f);
    }

    public static string? CurrentFile => dir is null ? null : Path.Combine(dir, $"rockshot-{DateTime.Now:yyyy-MM-dd}.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? e = null) =>
        Write("ERROR", e is null ? message : $"{message}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");

    private static void Write(string level, string message)
    {
        var file = CurrentFile;
        if (file is null) return;
        lock (Gate)
        {
            try { File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}"); }
            catch (IOException) { }
        }
    }

    private static void TryDelete(string f) { try { File.Delete(f); } catch (IOException) { } }
}

internal static class AppInfo
{
    public const string Name = "Rockshot";
    public const string AppId = "ai.qiaomu.rockshot";
    public const string RepoUrl = "https://github.com/joeseesun/rockshot-linux";
    public static string Version =>
        typeof(AppInfo).Assembly.GetName().Version is { } v
            ? $"{v.Major}.{v.Minor}.{v.Build}"
            : "0.6.2";
}
