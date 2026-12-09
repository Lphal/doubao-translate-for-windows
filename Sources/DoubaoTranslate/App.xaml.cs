using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DoubaoTranslate;

/// <summary>应用入口（对应 Mac 版的 DoubaoTranslateApp + AppDelegate）。</summary>
public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\com.local.doubaotranslate.singleInstance";

    private const string ShowMainEventName = @"Local\com.local.doubaotranslate.showMain";

    private Mutex? singleInstanceMutex;

    private bool ownsSingleInstance;

    private EventWaitHandle? showMainEvent;

    private RegisteredWaitHandle? showMainRegistration;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (SelectionAutomationWorker.IsWorkerRequest(e.Args))
        {
            try { Shutdown(SelectionAutomationWorker.Run(e.Args)); }
            catch (Exception error) { Console.Error.WriteLine(error); Shutdown(1); }
            return;
        }

        singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            // 已有实例在运行：通知它打开主窗口，然后退出（对应 Mac 版的 applicationShouldHandleReopen）。
            NotifyRunningInstance();
            Shutdown();
            return;
        }
        ownsSingleInstance = true;

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        // 闪退排查：钩子回调/线程池里的异常不会走 Dispatcher，
        // 这里至少把进程级未处理异常和未观察的任务异常落盘。
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        // 原生崩溃（访问违例 / 显卡驱动 / D3D 设备丢失）不经过 .NET，靠这个过滤器留现场。
        Native.CrashDumper.Install();
        RunMarker.Begin();

        AppLog.Info(
            $"启动 v{typeof(App).Assembly.GetName().Version} | " +
            $"OS {RuntimeInformation.OSDescription} | OS 架构 {RuntimeInformation.OSArchitecture} | " +
            $"进程架构 {RuntimeInformation.ProcessArchitecture} | {RuntimeInformation.FrameworkDescription} | PID {System.Diagnostics.Process.GetCurrentProcess().Id}");

        // 远程桌面 / 虚拟显示器切换时，DWM 与 D3D 会重建，是“卡死 2 秒后崩溃”的常见触发点，留个时间戳。
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        // 界面语言设为简体中文，让中文回退字体选到微软雅黑而不是日文字形。
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("zh-CN")));
        ThemeManager.ApplySystemTheme();

        showMainEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowMainEventName);
        showMainRegistration = ThreadPool.RegisterWaitForSingleObject(
            showMainEvent,
            (_, _) => Dispatcher.BeginInvoke(new Action(() => RuntimeCoordinator.Shared.OpenMainWindow())),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        RuntimeCoordinator.Shared.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        if (ownsSingleInstance)
        {
            RunMarker.End();
        }
        showMainRegistration?.Unregister(null);
        showMainEvent?.Dispose();
        if (ownsSingleInstance)
        {
            RuntimeCoordinator.Shared.DisposeRuntime();
            singleInstanceMutex?.ReleaseMutex();
        }
        singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    private static void NotifyRunningInstance()
    {
        try
        {
            var processName = Process.GetCurrentProcess().ProcessName;
            foreach (var process in Process.GetProcessesByName(processName))
            {
                using (process)
                {
                    if (process.Id == System.Diagnostics.Process.GetCurrentProcess().Id)
                    {
                        continue;
                    }
                    // 允许已运行的实例把自己提到前台（Windows 默认不允许后台进程抢前台）。
                    Native.NativeMethods.AllowSetForegroundWindow((uint)process.Id);
                }
            }
            if (EventWaitHandle.TryOpenExisting(ShowMainEventName, out var existing))
            {
                using (existing)
                {
                    existing.Set();
                }
            }
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // 找不到已运行的实例时直接退出即可。
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // 常驻工具不能因为一次异常悄悄退出：记录后继续运行。
        AppLog.Error("未处理的异常", e.Exception);
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        AppLog.Error(
            e.IsTerminating ? "进程级未处理异常（进程即将终止）" : "进程级未处理异常",
            e.ExceptionObject as Exception ?? new InvalidOperationException(e.ExceptionObject?.ToString() ?? "未知异常"));
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLog.Error("未观察到的任务异常", e.Exception);
        e.SetObserved();
    }

    private static void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        AppLog.Info("显示设置发生变化（分辨率/缩放/显示器插拔）——远程桌面与虚拟显示器切换时常见。");
    }

    private static void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        AppLog.Info($"会话切换：{e.Reason}");
    }
}
