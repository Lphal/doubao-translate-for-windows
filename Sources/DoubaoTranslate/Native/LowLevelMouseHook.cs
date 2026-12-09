using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace DoubaoTranslate.Native;

/// <summary>
/// 全局低级鼠标钩子，对应 Mac 版的 <c>NSEvent.addGlobalMonitorForEvents</c>。
///
/// 钩子跑在**自己的线程**上（带普通消息循环），不能装在 WPF UI 线程上：
/// 低级钩子的回调由安装它的线程执行，装在 UI 线程时，只要 WPF 在忙（布局、渲染、
/// 剪贴板、跨进程 COM 调用），全系统的鼠标输入都会跟着排队。而
/// <c>HKCU\Control Panel\Desktop\LowLevelHooksTimeout</c> 被远程控制类软件改成
/// 几十秒时，表现就从"钩子被系统摘掉"变成"整个桌面的鼠标卡死"。
///
/// 回调里只做一次指针解引用和事件转发，其余鼠标消息直接返回；
/// 任何异常都必须在回调内吞掉 —— 异常跨 native→managed 边界会让 .NET 直接
/// FailFast，进程无日志闪退。
/// </summary>
public sealed class LowLevelMouseHook : IDisposable
{
    /// <summary>回调（含下游钩子）超过这个时间就记日志，用来区分"我们慢"和"别的程序慢"。</summary>
    private const double SlowCallbackMilliseconds = 200;

    /// <summary>我们自己的转发耗时阈值：超过它说明回调里做了不该做的事。</summary>
    private const double SlowForwardMilliseconds = 20;

    private static readonly TimeSpan SlowLogInterval = TimeSpan.FromSeconds(5);

    private Thread? pumpThread;

    private uint pumpThreadId;

    private NativeMethods.HookProc? callback;

    private IntPtr hook;

    private volatile bool installed;

    private long lastSlowLogTimestamp;

    /// <summary>参数：消息（WM_LBUTTONDOWN / WM_LBUTTONUP）与物理像素坐标。回调在钩子线程上触发。</summary>
    public event Action<int, NativePoint>? Message;

    public bool IsInstalled => installed;

    public void Install()
    {
        if (pumpThread is { IsAlive: true })
        {
            return;
        }

        // 上一个线程已经退出（例如安装失败）时清掉，允许重新安装。
        pumpThread = null;

        var ready = new ManualResetEventSlim(false);
        pumpThread = new Thread(() => Pump(ready))
        {
            IsBackground = true,
            Name = "DoubaoTranslate.MouseHook",
        };
        pumpThread.SetApartmentState(ApartmentState.STA);
        pumpThread.Start();

        // 等钩子装好再继续，避免启动后头几个点击漏掉。
        ready.Wait(TimeSpan.FromSeconds(2));
    }

    private void Pump(ManualResetEventSlim ready)
    {
        try
        {
            pumpThreadId = NativeMethods.GetCurrentThreadId();
            callback = OnHookCalled;
            hook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_MOUSE_LL,
                callback,
                NativeMethods.GetModuleHandle(null),
                0);
            installed = hook != IntPtr.Zero;

            if (!installed)
            {
                AppLog.Error(
                    "安装鼠标钩子失败，划词将不可用",
                    new Win32Exception(Marshal.GetLastWin32Error()));
                return;
            }

            ready.Set();

            // 线程只要在收消息就行：钩子回调由系统投递到这个线程上执行。
            while (NativeMethods.GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                NativeMethods.TranslateMessage(ref message);
                NativeMethods.DispatchMessage(ref message);
            }
        }
        catch (Exception error)
        {
            AppLog.Error("鼠标钩子线程异常退出", error);
        }
        finally
        {
            installed = false;
            pumpThreadId = 0;
            ready.Set();
            Unhook();
            // 允许开关划词时重新安装：线程退出后下次 Install 会新建一个。
            pumpThread = null;
        }
    }

    private IntPtr OnHookCalled(int nCode, IntPtr wParam, IntPtr lParam)
    {
        var handle = hook;

        // 只关心左键按下/抬起。鼠标移动在全局钩子里每秒可能有上千条，
        // 一律在结构化解析之前返回，别让它们碰到托管堆。
        if (nCode < 0)
        {
            return NativeMethods.CallNextHookEx(handle, nCode, wParam, lParam);
        }

        var message = wParam.ToInt32();
        if (message != NativeMethods.WM_LBUTTONDOWN && message != NativeMethods.WM_LBUTTONUP)
        {
            return NativeMethods.CallNextHookEx(handle, nCode, wParam, lParam);
        }

        var start = Stopwatch.GetTimestamp();
        try
        {
            var data = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
            Message?.Invoke(message, data.pt);
            var forwarded = FrameworkCompat.GetElapsedTime(start).TotalMilliseconds;
            if (forwarded > SlowForwardMilliseconds)
            {
                LogSlowForward(forwarded, message);
            }
        }
        catch (Exception error)
        {
            // 绝不能把异常抛回系统：那会让进程直接 FailFast（无日志闪退）。
            ThreadPool.QueueUserWorkItem(_ => AppLog.Error("鼠标钩子回调异常", error));
        }

        var result = NativeMethods.CallNextHookEx(handle, nCode, wParam, lParam);
        var total = FrameworkCompat.GetElapsedTime(start).TotalMilliseconds;
        if (total > SlowCallbackMilliseconds)
        {
            LogSlowChain(total);
        }
        return result;
    }

    /// <summary>节流写日志：卡顿时鼠标消息很密，不能每条都落盘。</summary>
    private void LogSlowForward(double milliseconds, int message)
    {
        var now = Stopwatch.GetTimestamp();
        var last = Interlocked.Read(ref lastSlowLogTimestamp);
        if (last != 0 &&
            FrameworkCompat.GetElapsedTime(last, now) < SlowLogInterval)
        {
            return;
        }
        Interlocked.Exchange(ref lastSlowLogTimestamp, now);
        ThreadPool.QueueUserWorkItem(_ => AppLog.Info(
            $"鼠标钩子回调较慢：转发耗时 {milliseconds:F0} ms（消息 0x{message:X4}）。" +
            "这通常意味着 UI 线程过忙，或钩子事件处理里做了耗时操作。"));
    }

    private void LogSlowChain(double milliseconds)
    {
        var now = Stopwatch.GetTimestamp();
        var last = Interlocked.Read(ref lastSlowLogTimestamp);
        if (last != 0 &&
            FrameworkCompat.GetElapsedTime(last, now) < SlowLogInterval)
        {
            return;
        }
        Interlocked.Exchange(ref lastSlowLogTimestamp, now);
        ThreadPool.QueueUserWorkItem(_ => AppLog.Info(
            $"低级鼠标钩子链路耗时 {milliseconds:F0} ms：本程序转发很快，" +
            "钩子链上的其他程序可能导致等待。"));
    }

    private void Unhook()
    {
        var handle = hook;
        hook = IntPtr.Zero;
        if (handle != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(handle);
        }
        callback = null;
        installed = false;
    }

    public void Dispose()
    {
        var thread = pumpThread;
        pumpThread = null;
        if (thread is null)
        {
            Unhook();
            return;
        }

        var threadId = pumpThreadId;
        pumpThreadId = 0;
        if (threadId != 0)
        {
            // 让消息循环退出，由钩子线程自己卸载钩子。
            NativeMethods.PostThreadMessage(threadId, NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }
        if (!thread.Join(TimeSpan.FromSeconds(2)))
        {
            // 线程没在预期时间内退出：直接在调用线程卸载，避免全局钩子泄漏。
            AppLog.Error("鼠标钩子线程未按时退出", new TimeoutException("Join 超时，已直接卸载钩子"));
            Unhook();
        }
    }
}
