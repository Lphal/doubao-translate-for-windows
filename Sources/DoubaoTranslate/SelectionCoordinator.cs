using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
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

    private AppModel? model;

    private NativePoint? lastMouseDownPoint;

    private NativePoint lastClickPoint;

    private uint lastClickTick;

    private bool currentClickIsDouble;

    private CancellationTokenSource? pendingCaptureCts;

    private CancellationTokenSource? authWaitCts;

    private SelectionCapture? lastCapture;

    public SelectionCoordinator(SelectionPanels panels)
    {
        this.panels = panels;
    }

    /// <summary>划词总开关与黑名单只影响自动弹泡；快捷键 / 菜单的显式翻译不受限。</summary>
    private bool IsAutoSelectionEnabled
    {
        get
        {
            if (model is null || !model.SelectionTranslationEnabled)
            {
                return false;
            }
            var foregroundProcess = SelectionReader.GetForegroundProcessFileName();
            if (foregroundProcess is null)
            {
                return true;
            }
            return !model.SelectionBlacklist.Any(app => app.ProcessName == foregroundProcess);
        }
    }

    public void Start(AppModel targetModel)
    {
        if (model is not null)
        {
            return;
        }
        model = targetModel;
        panels.OnTranslateRequested += capture => Translate(capture, showResultImmediately: true);

        hook.Message += OnMouseMessage;
        hook.Install();

        // 全局钩子收不到本应用内的事件，这里补一个类处理器：
        // 未固定时，点击本应用其他窗口（主窗口 / 设置）也关闭结果面板。
        EventManager.RegisterClassHandler(
            typeof(Window),
            UIElement.PreviewMouseDownEvent,
            new MouseButtonEventHandler(OnApplicationMouseDown));
    }

    public void Stop()
    {
        pendingCaptureCts?.Cancel();
        pendingCaptureCts = null;
        authWaitCts?.Cancel();
        authWaitCts = null;
        hook.Dispose();
    }

    public void TranslateCurrentSelection()
    {
        _ = GuardedAsync(TranslateCurrentSelectionAsync, "翻译当前选区");
    }

    private async Task TranslateCurrentSelectionAsync()
    {
        var capture = await SelectionReader.CaptureWithFallbackAsync(
            preferredAnchor: null,
            allowCopyFallback: true,
            CancellationToken.None);
        if (capture is not null)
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
        var capture = await SelectionReader.ClipboardCaptureAsync();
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
        lastCapture = null;
    }

    private void OnMouseMessage(int message, NativePoint point)
    {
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
            HandleMouseUp(clickCount, point);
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

    private void HandleMouseUp(int clickCount, NativePoint mouseLocation)
    {
        if (panels.Contains(mouseLocation))
        {
            return;
        }
        if (!panels.IsBubbleVisible && !panels.IsResultPinned)
        {
            panels.HideAll();
        }

        if (!IsAutoSelectionEnabled)
        {
            panels.HideBubble();
            return;
        }

        pendingCaptureCts?.Cancel();
        var cts = new CancellationTokenSource();
        pendingCaptureCts = cts;
        _ = GuardedAsync(() => ShowBubbleAfterSelectionAsync(clickCount, mouseLocation, cts), "显示划词气泡");
    }

    private async Task ShowBubbleAfterSelectionAsync(
        int clickCount,
        NativePoint mouseLocation,
        CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(220, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cts.IsCancellationRequested)
        {
            return;
        }

        // 只有拖选或双击才允许 Ctrl+C 兜底，纯单击不是选择手势
        // （VS Code 空选区按 Ctrl+C 会复制光标所在行）。
        // 3pt 的拖动阈值按鼠标位置的屏幕缩放换算成物理像素。
        var threshold = 3 * MonitorGeometry.DpiScaleForWindow(NativeMethods.WindowFromPoint(mouseLocation));
        var isSelectionGesture = clickCount >= 2 ||
            (lastMouseDownPoint is { } down &&
             Math.Sqrt(Math.Pow(down.X - mouseLocation.X, 2) + Math.Pow(down.Y - mouseLocation.Y, 2)) >= threshold);

        var capture = await SelectionReader.CaptureWithFallbackAsync(mouseLocation, isSelectionGesture, cts.Token);
        if (cts.IsCancellationRequested)
        {
            return;
        }
        if (capture is null)
        {
            lastCapture = null;
            panels.HideBubble();
            return;
        }
        if (capture == lastCapture && panels.IsBubbleVisible)
        {
            return;
        }
        lastCapture = capture;
        panels.ShowBubble(capture.Value);
    }

    private void OnApplicationMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (model is null || panels.IsResultPinned || sender is not Window window || panels.IsPanelWindow(window))
        {
            return;
        }
        panels.HideResult();
    }

    private void Translate(SelectionCapture capture, bool showResultImmediately)
    {
        if (model is null)
        {
            return;
        }
        panels.HideBubble();

        if (model.AuthState.Kind == DoubaoTranslateCore.AuthStatusKind.Checking)
        {
            // 启动时的登录检查尚未完成：等检查结束再决定，避免误弹登录框。
            authWaitCts?.Cancel();
            var cts = new CancellationTokenSource();
            authWaitCts = cts;
            _ = GuardedAsync(() => TranslateAfterAuthCheckAsync(capture, showResultImmediately, cts), "等待登录检查后翻译");
            return;
        }

        if (!model.AuthState.IsSignedIn)
        {
            RuntimeCoordinator.Shared.OpenMainWindow();
            model.ShowLogin();
            return;
        }

        // 富文本补全可能涉及剪贴板兜底，先让结果窗口出现，
        // 避免这段准备时间被误认为快捷键没有响应。
        if (showResultImmediately)
        {
            panels.ShowResult(capture.Anchor);
        }

        _ = GuardedAsync(() => TranslateWithFormattingAsync(capture), "翻译划词内容");
    }

    private async Task TranslateAfterAuthCheckAsync(
        SelectionCapture capture,
        bool showResultImmediately,
        CancellationTokenSource cts)
    {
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
            return;
        }
        if (model!.AuthState.IsSignedIn)
        {
            Translate(capture, showResultImmediately);
        }
        else
        {
            RuntimeCoordinator.Shared.OpenMainWindow();
            model.ShowLogin();
        }
    }

    private async Task TranslateWithFormattingAsync(SelectionCapture capture)
    {
        // 富文本只是锦上添花：补全失败也必须用已读到的原文继续翻译，
        // 否则结果面板会一直停在空白状态（异常在 fire-and-forget 任务里会被静默丢弃）。
        var enriched = capture;
        try
        {
            enriched = await SelectionReader.EnrichFormattingAsync(capture, CancellationToken.None);
        }
        catch (Exception error)
        {
            AppLog.Error("补全划词富文本失败", error);
        }
        model?.TranslateSelection(enriched.Text, enriched.FormattedText);
    }

    public void Dispose()
    {
        Stop();
    }
}
