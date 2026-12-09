using System;
using System.IO;

namespace DoubaoTranslate;

/// <summary>
/// 运行标记：启动时写，正常退出时删。下次启动如果发现标记还在，说明上次是被直接终止的
/// （原生崩溃、OOM 被系统杀、任务管理器结束进程），这样日志里能区分“崩溃”和“用户退出”。
/// </summary>
internal static class RunMarker
{
    private static readonly string MarkerPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DoubaoTranslate",
        "running.marker");

    public static void Begin()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(MarkerPath)!);
            if (File.Exists(MarkerPath))
            {
                var previous = File.ReadAllText(MarkerPath).Trim();
                AppLog.Info(
                    $"上次运行没有正常退出（上次启动于 {previous}）——进程曾崩溃或被强制结束。");
            }
            File.WriteAllText(MarkerPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}, PID {System.Diagnostics.Process.GetCurrentProcess().Id}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 标记失败不影响运行。
        }
    }

    public static void End()
    {
        try
        {
            File.Delete(MarkerPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
        }
    }
}
