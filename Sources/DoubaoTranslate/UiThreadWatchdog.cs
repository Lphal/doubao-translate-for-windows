using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using DoubaoTranslate.Native;

namespace DoubaoTranslate;

/// <summary>
/// 从后台线程定期向 UI 队列发送探测，排队过久时记录延迟。
/// </summary>
internal sealed class UiThreadWatchdog : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan BlockedThreshold = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan LogThrottle = TimeSpan.FromSeconds(10);

    private readonly Dispatcher dispatcher;

    private readonly CancellationTokenSource cancellation = new();

    public UiThreadWatchdog()
    {
        dispatcher = Dispatcher.CurrentDispatcher;
        var thread = new Thread(Monitor)
        {
            IsBackground = true,
            Name = "DoubaoTranslate.UiWatchdog",
        };
        thread.Start();
    }

    private void Monitor()
    {
        var token = cancellation.Token;
        try
        {
            while (!token.WaitHandle.WaitOne(Interval))
            {
                if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                {
                    return;
                }

                var started = Stopwatch.GetTimestamp();
                var operation = dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
                var nextLog = BlockedThreshold;
                while (!operation.Task.Wait((int)Interval.TotalMilliseconds, token))
                {
                    var elapsed = FrameworkCompat.GetElapsedTime(started);
                    if (elapsed >= nextLog)
                    {
                        AppLog.Info($"UI 队列探测已等待 {elapsed.TotalMilliseconds:F0} ms，尚未执行。{DescribeMemory()}");
                        nextLog = elapsed + LogThrottle;
                    }
                }
                var total = FrameworkCompat.GetElapsedTime(started);
                if (total >= BlockedThreshold)
                {
                    AppLog.Info($"UI 队列探测已恢复，总等待 {total.TotalMilliseconds:F0} ms。{DescribeMemory()}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is InvalidOperationException or TaskCanceledException or AggregateException)
        {
            if (!token.IsCancellationRequested && !dispatcher.HasShutdownStarted)
            {
                AppLog.Error("UI 队列监测已停止", error);
            }
        }
    }

    /// <summary>
    /// 区分“UI 线程在跑我们自己/系统的代码”和“机器内存吃紧、GC 或换页把线程卡住”。
    /// GC.GetTotalMemory(false) 与 GlobalMemoryStatusEx 都不触发收集，代价很小。
    /// </summary>
    private static string DescribeMemory()
    {
        var managed = GC.GetTotalMemory(forceFullCollection: false) / (1024 * 1024);
        var collections = $"{GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}";
        var status = new NativeMethods.MEMORYSTATUSEX
        {
            dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>(),
        };
        if (!NativeMethods.GlobalMemoryStatusEx(ref status))
        {
            return $" 托管堆 {managed} MB，GC 次数 0/1/2={collections}";
        }
        return $" 托管堆 {managed} MB，GC 次数 0/1/2={collections}，" +
               $"可用物理内存 {status.ullAvailPhys / (1024 * 1024)} MB / 共 {status.ullTotalPhys / (1024 * 1024)} MB（负载 {status.dwMemoryLoad}%）";
    }

    public void Dispose() => cancellation.Cancel();
}
