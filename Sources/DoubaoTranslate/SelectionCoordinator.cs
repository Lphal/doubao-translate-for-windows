using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using DoubaoTranslate.Native;

namespace DoubaoTranslate;

/// <summary>
/// 划词流程协调（对应 Mac 版的 SelectionCoordinator）：
/// 监听全局鼠标事件，选区出现后弹出气泡，点击气泡或按快捷键时发起翻译。
/// 所有成员在 UI 线程调用。
/// </summary>
public sealed class SelectionCoordinator : IDisposable
{
    private readonly SelectionPanels panels;

    private readonly LowLevelMouseHook hook = new();

    /// <summary>钩子跑在独立线程上，事件统一排到这个（UI）线程处理。</summary>
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;

    private AppModel? model;

    private NativePoint? lastMouseDownPoint;

    private NativePoint lastClickPoint;

    private uint lastClickTick;

    private bool currentClickIsDouble;

    private CancellationTokenSource? pendingCaptureCts;

    private CancellationTokenSource? authWaitCts;

    private int selectionTranslationVersion;

    /// <summary>只记一次：确认钩子真的在工作（排障时区分“没收到鼠标”和“读不到选区”）。</summary>
    private bool loggedFirstMouseEvent;

    public SelectionCoordinator(SelectionPanels panels)
    {
        this.panels = panels;
    }

    /// <summary>
    /// 划词总开关与黑名单只影响自动弹泡；快捷键 / 菜单的显式翻译不受限。
    /// 跨进程查前台程序名放到线程池：这一步在有安全软件的机器上可能要几十上百毫秒，
    /// 而它是在鼠标抬起后立即执行的，绝不能占着 UI 线程。
    /// </summary>
    private async Task<bool> IsAutoSelectionEnabledAsync(CancellationToken cancellationToken)
    {
        if (model is null || !model.SelectionTranslationEnabled)
        {
            return false;
        }
        var blacklist = model.SelectionBlacklist;
        if (blacklist.Count == 0)
        {
            return true;
        }
        var foregroundProcess = await Task.Run(
            SelectionReader.GetForegroundProcessFileName,
            cancellationToken);
        return foregroundProcess is null || !blacklist.Any(app => app.ProcessName == foregroundProcess);
    }

    public void Start(AppModel targetModel)
    {
        if (model is not null)
        {
            return;
        }
        model = targetModel;
        panels.OnTranslateRequested += capture =>
        {
            var trace = new SelectionTranslationTrace();
            trace.Log("点击悬浮图标");
            Translate(capture, showResultImmediately: true, trace);
        };

        hook.Message += OnHookMessage;
        model.PropertyChanged += OnModelPropertyChanged;
        UpdateHookState();

        // 全局钩子收不到本应用内的事件，这里补一个类处理器：
        // 未固定时，点击本应用其他窗口（主窗口 / 设置）也关闭结果面板。
        EventManager.RegisterClassHandler(
            typeof(Window),
            UIElement.PreviewMouseDownEvent,
            new MouseButtonEventHandler(OnApplicationMouseDown));
    }

    /// <summary>
    /// 划词总开关关闭时干脆不装全局钩子：不监听鼠标，就没有任何输入开销。
    /// 开启后再装回去。
    /// </summary>
    private void UpdateHookState()
    {
        if (model is null)
        {
            return;
        }
        if (model.SelectionTranslationEnabled)
        {
            SelectionAutomationWorker.StartWarmup();
            hook.Install();
            return;
        }
        SelectionAutomationWorker.StopWarmup();
        hook.Dispose();
        panels.HideBubble();
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.SelectionTranslationEnabled))
        {
            UpdateHookState();
        }
    }

    public void Stop()
    {
        pendingCaptureCts?.Cancel();
        pendingCaptureCts = null;
        SelectionAutomationWorker.StopWarmup();
        selectionTranslationVersion++;
        authWaitCts?.Cancel();
        authWaitCts = null;
        hook.Message -= OnHookMessage;
        hook.Dispose();
        model?.PropertyChanged -= OnModelPropertyChanged;
    }

    public void TranslateCurrentSelection()
    {
        pendingCaptureCts?.Cancel();
        var cts = new CancellationTokenSource();
        pendingCaptureCts = cts;
        _ = GuardedAsync(() => TranslateCurrentSelectionAsync(cts.Token), "翻译当前选区");
    }

    private async Task TranslateCurrentSelectionAsync(CancellationToken cancellationToken)
    {
        var capture = await SelectionReader.CaptureWithFallbackAsync(
            preferredAnchor: null,
            allowCopyFallback: true,
            cancellationToken,
            includeFormatting: model?.RichTextEnabled == true);
        if (!cancellationToken.IsCancellationRequested && capture is not null)
        {
            Translate(capture.Value, showResultImmediately: true);
        }
    }

    public void TranslateClipboard()
    {
        _ = GuardedAsync(TranslateClipboardAsync, "翻译剪贴板");
    }

    private async Task TranslateClipboardAsync()
    {
        var capture = await SelectionReader.ClipboardCaptureAsync(model?.RichTextEnabled == true);
        if (capture is not null)
        {
            Translate(capture.Value, showResultImmediately: true);
        }
    }

    /// <summary>
    /// 这些流程都是 fire-and-forget 的（由鼠标钩子、托盘菜单触发），
    /// 异常必须在这里记录并吞掉，否则会静默丢失、表现为“点了没反应”。
    /// </summary>
    private static async Task GuardedAsync(Func<Task> action, string context)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            AppLog.Error(context, error);
        }
    }

    public void HidePanels()
    {
        pendingCaptureCts?.Cancel();
        pendingCaptureCts = null;
        panels.HideAll();
    }

    /// <summary>
    /// 在钩子的专用线程上触发：这里只把事件排到 UI 线程就返回，
    /// 不碰任何 WPF 对象，保证全系统鼠标输入不会被本应用的处理拖住。
    /// </summary>
    private void OnHookMessage(int message, NativePoint point)
    {
        try
        {
            var wasOnPanel = panels.ContainsAtMouseEvent(point);
            dispatcher.BeginInvoke(
                DispatcherPriority.Input,
                new Action(() => ProcessMouseMessage(message, point, wasOnPanel)));
        }
        catch (Exception error) when (error is InvalidOperationException or TaskCanceledException)
        {
            // 正在退出：事件直接丢弃。
        }
    }

    private void ProcessMouseMessage(int message, NativePoint point, bool wasOnPanel)
    {
        if (!loggedFirstMouseEvent && message == NativeMethods.WM_LBUTTONUP)
        {
            loggedFirstMouseEvent = true;
            AppLog.Info("鼠标钩子已收到左键事件，划词监听工作正常。");
        }

        if (message == NativeMethods.WM_LBUTTONDOWN)
        {
            lastMouseDownPoint = point;
            var tick = (uint)Environment.TickCount;
            var isDouble = IsWithinDoubleClick(tick, point);
            currentClickIsDouble = isDouble;
            lastClickPoint = point;
            lastClickTick = tick;
        }
        else if (message == NativeMethods.WM_LBUTTONUP)
        {
            var clickCount = currentClickIsDouble ? 2 : 1;
            currentClickIsDouble = false;
            HandleMouseUp(clickCount, point, wasOnPanel);
        }
    }

    /// <summary>低级鼠标钩子不提供点击计数，按系统的双击时间和双击距离自己判断。</summary>
    private bool IsWithinDoubleClick(uint tick, NativePoint point)
    {
        if (unchecked(tick - lastClickTick) > NativeMethods.GetDoubleClickTime())
        {
            return false;
        }
        var deltaX = point.X - lastClickPoint.X;
        var deltaY = point.Y - lastClickPoint.Y;
        return Math.Abs(deltaX) <= NativeMethods.GetSystemMetrics((int)NativeMethods.SM_CXDOUBLECLK) / 2 &&
               Math.Abs(deltaY) <= NativeMethods.GetSystemMetrics((int)NativeMethods.SM_CYDOUBLECLK) / 2;
    }

    private void HandleMouseUp(int clickCount, NativePoint mouseLocation, bool wasOnPanel)
    {
        var started = Stopwatch.GetTimestamp();

        if (wasOnPanel || panels.Contains(mouseLocation))
        {
            return;
        }
        panels.HideBubble();
        if (!panels.IsResultPinned)
        {
            panels.HideResult();
        }

        pendingCaptureCts?.Cancel();

        // 单击可能只是让原窗口重新获得焦点，不能把已有选区当成新的划词。
        var threshold = 3 * MonitorGeometry.DpiScaleForWindow(NativeMethods.WindowFromPoint(mouseLocation));
        var isSelectionGesture = clickCount >= 2 ||
            (lastMouseDownPoint is { } down &&
             Math.Sqrt(Math.Pow(down.X - mouseLocation.X, 2) + Math.Pow(down.Y - mouseLocation.Y, 2)) >= threshold);
        if (!isSelectionGesture)
        {
            return;
        }

        // 这里只做不查进程、不碰磁盘的判断；黑名单查询放到异步路径里，避免占住 UI 线程。
        if (model is null || !model.SelectionTranslationEnabled)
        {
            panels.HideBubble();
            return;
        }

        var cts = new CancellationTokenSource();
        pendingCaptureCts = cts;
        _ = GuardedAsync(() => ShowBubbleAfterSelectionAsync(clickCount, mouseLocation, cts), "显示划词气泡");

        var elapsed = FrameworkCompat.GetElapsedTime(started).TotalMilliseconds;
        if (elapsed > 200)
        {
            AppLog.Info($"鼠标抬起处理耗时 {elapsed:F0} ms（正常应小于 1 ms）。");
        }
    }

    private async Task ShowBubbleAfterSelectionAsync(
        int clickCount,
        NativePoint mouseLocation,
        CancellationTokenSource cts)
    {
        // 安全检查与短暂的选区稳定等待同时进行，避免串行等待。
        bool enabled;
        try
        {
            var enabledTask = IsAutoSelectionEnabledAsync(cts.Token);
            var settleTask = Task.Delay(100, cts.Token);
            enabled = await enabledTask;
            await settleTask;
            cts.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!enabled)
        {
            panels.HideBubble();
            return;
        }

        var captureStarted = Stopwatch.GetTimestamp();
        SelectionCapture? capture;
        try
        {
            capture = await SelectionReader.CaptureWithFallbackAsync(mouseLocation, allowCopyFallback: true, cts.Token, includeFormatting: model?.RichTextEnabled == true);
        }
        catch (OperationCanceledException)
        {
            // 新的点击已经接管：这次读取作废，不当成错误记录。
            return;
        }
        var captureMilliseconds = FrameworkCompat.GetElapsedTime(captureStarted).TotalMilliseconds;
        if (captureMilliseconds > 500)
        {
            AppLog.Info(
                $"划词读取耗时 {captureMilliseconds:F0} ms（UIA / 复制兜底）；点击次数={clickCount}。");
        }

        if (cts.IsCancellationRequested)
        {
            return;
        }
        if (capture is null)
        {
            panels.HideBubble();
            return;
        }
        panels.ShowBubble(capture.Value, mouseLocation);
    }

    private void OnApplicationMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (model is null || panels.IsResultPinned || sender is not Window window || panels.IsPanelWindow(window))
        {
            return;
        }
        panels.HideResult();
    }

    private void Translate(SelectionCapture capture, bool showResultImmediately, SelectionTranslationTrace? trace = null)
    {
        if (model is null)
        {
            return;
        }
        panels.HideBubble();
        var version = ++selectionTranslationVersion;
        authWaitCts?.Cancel();

        if (model.AuthState.Kind == DoubaoTranslateCore.AuthStatusKind.Checking)
        {
            // 启动时的登录检查尚未完成：等检查结束再决定，避免误弹登录框。
            authWaitCts?.Cancel();
            var cts = new CancellationTokenSource();
            authWaitCts = cts;
            trace?.Log("开始等待登录检查");
            _ = GuardedAsync(() => TranslateAfterAuthCheckAsync(capture, showResultImmediately, cts, trace), "等待登录检查后翻译");
            return;
        }

        if (!model.AuthState.IsSignedIn)
        {
            trace?.Log("未登录，翻译未开始");
            RuntimeCoordinator.Shared.OpenMainWindow();
            model.ShowLogin();
            return;
        }

        // 富文本补全可能涉及剪贴板兜底，先让结果窗口出现，
        // 避免这段准备时间被误认为快捷键没有响应。
        if (showResultImmediately)
        {
            var windowStarted = Stopwatch.GetTimestamp();
            model.PrepareSelectionTranslation(capture.Text, capture.FormattedText);
            panels.ShowResult(capture.Anchor);
            trace?.Log("结果窗口已准备加载状态，等待界面绘制", windowStarted);
        }

        _ = GuardedAsync(() => TranslateWithFormattingAsync(capture, version, trace), "翻译划词内容");
    }

    private async Task TranslateAfterAuthCheckAsync(
        SelectionCapture capture,
        bool showResultImmediately,
        CancellationTokenSource cts,
        SelectionTranslationTrace? trace)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            await model!.WaitForBootstrapAsync();
        }
        catch
        {
            // 启动检查本身不会抛出；这里只是兜底。
        }

        if (cts.IsCancellationRequested)
        {
            trace?.Log("等待登录检查时已取消", started);
            return;
        }
        trace?.Log("登录检查结束", started);
        if (model!.AuthState.IsSignedIn)
        {
            Translate(capture, showResultImmediately, trace);
        }
        else
        {
            trace?.Log("未登录，翻译未开始");
            RuntimeCoordinator.Shared.OpenMainWindow();
            model.ShowLogin();
        }
    }

    private async Task TranslateWithFormattingAsync(SelectionCapture capture, int version, SelectionTranslationTrace? trace)
    {
        // 富文本只是锦上添花：补全失败也必须用已读到的原文继续翻译，
        // 否则结果面板会一直停在空白状态（异常在 fire-and-forget 任务里会被静默丢弃）。
        var enriched = capture;
        var started = Stopwatch.GetTimestamp();
        try
        {
            if (model?.RichTextEnabled == true)
                enriched = await SelectionReader.EnrichFormattingAsync(capture, CancellationToken.None, trace);
            else
            {
                enriched = capture with { FormattedText = null };
                trace?.Log("富文本已关闭，使用纯文本");
            }
        }
        catch (Exception error)
        {
            AppLog.Error("补全划词富文本失败", error);
        }
        trace?.Log("富文本准备完成", started);
        if (version == selectionTranslationVersion)
        {
            model?.TranslateSelection(enriched.Text, enriched.FormattedText, trace);
        }
        else
        {
            trace?.Log("已被新的划词翻译取代");
        }
    }

    public void Dispose()
    {
        Stop();
    }
}
