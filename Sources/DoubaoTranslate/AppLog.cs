using System;
using System.IO;
using System.Text;

namespace DoubaoTranslate;

/// <summary>将运行信息和异常写入有限大小的本地日志。</summary>
public static class AppLog
{
    private static readonly RollingLogFile Log = new RollingLogFile(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DoubaoTranslate", "app.log"));

    public static void Info(string message) => Log.Write("INFO", message);

    public static void Error(string context, Exception error) =>
        Log.Write("ERROR", context + Environment.NewLine + error);
}

/// <summary>当前文件和 3 个历史文件各不超过 512 KiB；截断异常等单条超长内容。</summary>
internal sealed class RollingLogFile
{
    internal const int MaxBytes = 512 * 1024;
    private const int MaxEntryCharacters = 64 * 1024;
    private const int BackupCount = 3;
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private readonly object gate = new();
    private readonly string path;

    internal RollingLogFile(string path) => this.path = path;

    internal void Write(string level, string content)
    {
        try
        {
            if (content.Length > MaxEntryCharacters)
                content = content.Substring(0, MaxEntryCharacters) + "…（日志内容已截断）";
            var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {content}{Environment.NewLine}{Environment.NewLine}";
            var bytes = Utf8.GetBytes(entry);
            lock (gate)
            {
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                if (File.Exists(path) && new FileInfo(path).Length + bytes.Length > MaxBytes)
                {
                    for (var index = BackupCount - 1; index >= 1; index--)
                    {
                        var previous = $"{path}.{index}";
                        if (File.Exists(previous)) FrameworkCompat.MoveOverwrite(previous, $"{path}.{index + 1}");
                    }
                    FrameworkCompat.MoveOverwrite(path, $"{path}.1");
                }
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                stream.Write(bytes, 0, bytes.Length);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // 日志写入失败不能影响翻译。
        }
    }
}
