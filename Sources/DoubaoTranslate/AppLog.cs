using System;
using System.IO;
using System.Text;

namespace DoubaoTranslate;

/// <summary>把关键事件与未处理异常追加到本地日志，方便排查“用着用着失效 / 闪退”这类问题。</summary>
public static class AppLog
{
    private static readonly object Gate = new();

    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DoubaoTranslate",
        "error.log");

    /// <summary>诊断信息（启动环境、UI 线程卡顿、钩子耗时等），不带异常。</summary>
    public static void Info(string message)
    {
        Write(message);
    }

    public static void Error(string context, Exception error)
    {
        Write(context + Environment.NewLine + error);
    }

    private static void Write(string content)
    {
        try
        {
            lock (Gate)
            {
                var directory = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 512 * 1024)
                {
                    for (var index = 2; index >= 1; index--)
                    {
                        var previous = $"{LogPath}.{index}";
                        if (File.Exists(previous))
                        {
                            FrameworkCompat.MoveOverwrite(previous, $"{LogPath}.{index + 1}");
                        }
                    }
                    FrameworkCompat.MoveOverwrite(LogPath, $"{LogPath}.1");
                }
                File.AppendAllText(
                    LogPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {content}{Environment.NewLine}{Environment.NewLine}",
                    Encoding.UTF8);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // 写日志失败不能再抛出去。
        }
    }
}
