using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;

namespace DoubaoTranslate;

/// <summary>应用入口（对应 Mac 版的 DoubaoTranslateApp + AppDelegate）。</summary>
public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\com.local.doubaotranslate.singleInstance";

    private const string ShowMainEventName = @"Local\com.local.doubaotranslate.showMain";

    private Mutex? singleInstanceMutex;

    private EventWaitHandle? showMainEvent;

    private RegisteredWaitHandle? showMainRegistration;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            // 已有实例在运行：通知它打开主窗口，然后退出（对应 Mac 版的 applicationShouldHandleReopen）。
            NotifyRunningInstance();
            Shutdown();
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += OnDispatcherUnhandledException;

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
        showMainRegistration?.Unregister(null);
        showMainEvent?.Dispose();
        RuntimeCoordinator.Shared.DisposeRuntime();
        singleInstanceMutex?.ReleaseMutex();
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
                    if (process.Id == Environment.ProcessId)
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
}
