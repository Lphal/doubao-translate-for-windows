using System.Diagnostics;
using System.Threading;

namespace DoubaoTranslate;

/// <summary>记录一次悬浮图标翻译的阶段耗时，不记录翻译内容。</summary>
internal sealed class SelectionTranslationTrace
{
    private static int nextId;
    private readonly int id = Interlocked.Increment(ref nextId);
    private readonly long started = Stopwatch.GetTimestamp();
    private int httpRequests;

    internal int NextHttpRequest() => Interlocked.Increment(ref httpRequests);

    internal void Log(string stage, long? stageStarted = null)
    {
        var now = Stopwatch.GetTimestamp();
        var total = FrameworkCompat.GetElapsedTime(started, now).TotalMilliseconds;
        var elapsed = stageStarted is long timestamp
            ? $"，阶段耗时 {FrameworkCompat.GetElapsedTime(timestamp, now).TotalMilliseconds:F0} ms"
            : string.Empty;
        AppLog.Info($"划词翻译 #{id}：{stage}{elapsed}，点击后累计 {total:F0} ms。");
    }
}
