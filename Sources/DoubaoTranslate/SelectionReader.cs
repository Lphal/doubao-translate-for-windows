using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Threading;
using DoubaoTranslate.Native;
using DoubaoTranslateCore;

namespace DoubaoTranslate;

/// <summary>一次划词读取的结果；锚点是物理像素矩形，用作气泡和结果浮窗的定位参照。</summary>
public readonly record struct SelectionCapture(
    string Text, NativeRect Anchor, string? FormattedText = null,
    IntPtr SourceWindow = default, uint SourceProcessId = 0);

/// <summary>
/// 跨应用读取选中的文字，对应 Mac 版的 SelectionReader.swift。
/// 首选 UI Automation 读取选区；支持的应用读取失败时，在拖选或双击后模拟 Ctrl+C 并恢复剪贴板。
/// </summary>
public static class SelectionReader
{
    private const int MaximumTextLength = 10_000;

    private static bool isCopyFallbackActive;

    /// <summary>
    /// 需要 Ctrl+C 兜底的应用（进程可执行文件名，不含 .exe）。
    /// 这些应用的网页内容无障碍树要按需唤醒，且常拿不到选区样式；
    /// 其余应用避免动用户剪贴板。办公软件加入是因为它们是富文本的主要来源。
    /// </summary>
    public static readonly HashSet<string> FallbackProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Chromium 系浏览器
        "chrome", "msedge", "msedgebeta", "msedgedev", "msedgecanary",
        "brave", "vivaldi", "operastable", "opera", "arc",
        // WebView2 承载的网页内容（新版 Outlook 等）
        "msedgewebview2",
        // Firefox
        "firefox", "firefox-developer", "firefoxdeveloperedition", "nightly",
        // Electron 编辑器
        "code", "code - insiders",
        // 办公软件
        "winword", "wps",
    };

    internal readonly record struct ForegroundApp(IntPtr Window, uint ProcessId, string ProcessName);

    private readonly record struct ClipboardContent(string? Text, string? Rtf, string? Html);

    /// <summary>前台应用的可执行文件名（小写，含 .exe），用于和划词黑名单比较。</summary>
    public static string? GetForegroundProcessFileName()
    {
        return GetForegroundApp() is { } app ? app.ProcessName.ToLowerInvariant() + ".exe" : null;
    }

    /// <summary>通过 UI Automation 读取前台应用的选区。</summary>
    public static async Task<SelectionCapture?> CaptureAsync(NativePoint? preferredAnchor, CancellationToken cancellationToken)
    {
        if (GetForegroundApp() is not { } app)
        {
            return null;
        }

        return (await CaptureAutomationAsync(app, preferredAnchor, cancellationToken)).Capture;
    }

    private static async Task<SelectionAutomationWorker.Result> CaptureAutomationAsync(
        ForegroundApp app, NativePoint? preferredAnchor, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var result = await SelectionAutomationWorker.CaptureAsync(app, preferredAnchor, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsForegroundApp(app))
        {
            return new SelectionAutomationWorker.Result(null, true);
        }
        var elapsed = FrameworkCompat.GetElapsedTime(started);
        if (elapsed > TimeSpan.FromMilliseconds(500))
        {
            AppLog.Info($"UI Automation 选区读取耗时 {elapsed.TotalMilliseconds:F0} ms，成功={result.Capture is not null}。");
        }
        return result.Capture is { } capture
            ? result with { Capture = capture with { SourceWindow = app.Window, SourceProcessId = app.ProcessId } }
            : result;
    }

    /// <summary>
    /// 带兜底的划词读取：先走 UI Automation；浏览器 / Electron 编辑器拿不到选中文本时，
    /// 失败且本次是拖选 / 双击手势时，模拟 Ctrl+C 从剪贴板读取（读取后恢复剪贴板）。
    /// </summary>
    public static async Task<SelectionCapture?> CaptureWithFallbackAsync(
        NativePoint? preferredAnchor,
        bool allowCopyFallback,
        CancellationToken cancellationToken,
        bool includeFormatting = true)
    {
        if (GetForegroundApp() is not { } originalApp)
        {
            return null;
        }
        var attempt = await CaptureAutomationAsync(originalApp, preferredAnchor, cancellationToken);
        if (attempt.Capture is { } capture)
        {
            return capture;
        }

        if (!IsForegroundApp(originalApp) || !FallbackProcessNames.Contains(originalApp.ProcessName))
        {
            return null;
        }

        if (!allowCopyFallback)
        {
            return null;
        }
        return await CaptureViaCopyAsync(preferredAnchor, cancellationToken, originalApp, includeFormatting: includeFormatting);
    }

    /// <summary>
    /// 浮泡出现后、真正发起翻译前再补一次富文本读取。
    /// UI Automation 不返回选区样式，所以富文本只能来自支持的应用的 Ctrl+C 兜底。
    /// </summary>
    public static async Task<SelectionCapture> EnrichFormattingAsync(
        SelectionCapture capture,
        CancellationToken cancellationToken)
        => await EnrichFormattingAsync(capture, cancellationToken, null);

    internal static async Task<SelectionCapture> EnrichFormattingAsync(
        SelectionCapture capture,
        CancellationToken cancellationToken,
        SelectionTranslationTrace? trace)
    {
        if (capture.FormattedText is not null)
        {
            trace?.Log("富文本：选区已带格式，跳过复制");
            return capture;
        }

        if (capture.SourceWindow == IntPtr.Zero ||
            GetForegroundApp() is not { } app || !FallbackProcessNames.Contains(app.ProcessName) ||
            app.Window != capture.SourceWindow || app.ProcessId != capture.SourceProcessId)
        {
            trace?.Log("富文本：来源不支持或焦点已变化，跳过复制");
            return capture;
        }

        var anchorPoint = new NativePoint(capture.Anchor.Left, capture.Anchor.Top);
        if (await CaptureViaCopyAsync(anchorPoint, cancellationToken, app, trace) is not { } copied)
        {
            trace?.Log("富文本：未读取到复制内容，使用原选区");
            return capture;
        }
        var matchStarted = Stopwatch.GetTimestamp();
        var matches = SelectionRichText.MatchesSelection(copied.Text, capture.Text);
        trace?.Log($"富文本：选区内容核对完成，匹配={matches}", matchStarted);
        if (!matches) return capture;
        trace?.Log($"富文本：补全结束，含格式={copied.FormattedText is not null}");
        return capture with { Text = copied.Text, FormattedText = copied.FormattedText };
    }

    /// <summary>翻译剪贴板：读取文字与富文本格式，在鼠标位置弹出结果。</summary>
    public static async Task<SelectionCapture?> ClipboardCaptureAsync(bool includeFormatting = true)
    {
        var content = await ReadClipboardAsync(includeFormatting);
        if (content.Text is null || content.Text.Length == 0)
        {
            return null;
        }

        var text = content.Text.Trim();
        if (text.Length == 0 || TextMetrics.Count(text) > MaximumTextLength)
        {
            return null;
        }
        var formattedText = includeFormatting ? SelectionRichText.MarkdownFromRichText(content.Rtf, content.Html, text) : null;
        return new SelectionCapture(text, MouseAnchor(null), formattedText);
    }

    private static ForegroundApp? GetForegroundApp()
    {
        var window = NativeMethods.GetForegroundWindow();
        if (window == IntPtr.Zero)
        {
            return null;
        }

        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        if (processId == 0 || processId == (uint)System.Diagnostics.Process.GetCurrentProcess().Id)
        {
            return null;
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);
            var processName = process.ProcessName;
            return processName.Length == 0 ? null : new ForegroundApp(window, processId, processName);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    private static bool IsForegroundApp(ForegroundApp app)
    {
        var window = NativeMethods.GetForegroundWindow();
        if (window != app.Window)
        {
            return false;
        }
        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        return processId == app.ProcessId;
    }

    internal static SelectionCapture? CaptureUsingAutomation(ForegroundApp app, NativePoint? preferredAnchor)
    {
        try
        {
            if (!IsForegroundApp(app))
            {
                return null;
            }
            var element = FindTargetElement(app);
            if (element is null || element.Current.IsPassword)
            {
                return null;
            }

            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) || pattern is not TextPattern textPattern)
            {
                return null;
            }

            var ranges = textPattern.GetSelection();
            if (ranges is null || ranges.Length == 0)
            {
                return null;
            }

            var text = string.Join("\n", ranges.Select(range => range.GetText(-1))).Trim();
            if (text.Length == 0 || TextMetrics.Count(text) > MaximumTextLength)
            {
                return null;
            }

            return IsForegroundApp(app)
                ? new SelectionCapture(text, BoundingRectangle(ranges) ?? MouseAnchor(preferredAnchor))
                : null;
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            return null;
        }
    }

    private static AutomationElement? FindTargetElement(ForegroundApp app)
    {
        try
        {
            var focused = AutomationElement.FocusedElement;
            // 焦点元素可能已不属于前台窗口（例如焦点刚切换），核对进程后再采用。
            if (focused is not null && focused.Current.ProcessId == (int)app.ProcessId)
            {
                return focused;
            }
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException)
        {
        }

        try
        {
            return AutomationElement.FromHandle(app.Window);
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            return null;
        }
    }

    /// <summary>选区各行的外接矩形（UIA 返回物理像素的 x,y,w,h 序列）。</summary>
    private static NativeRect? BoundingRectangle(TextPatternRange[] ranges)
    {
        var left = double.PositiveInfinity;
        var top = double.PositiveInfinity;
        var right = double.NegativeInfinity;
        var bottom = double.NegativeInfinity;
        var found = false;

        foreach (var range in ranges)
        {
            // UIA 的 GetBoundingRectangles() 在 .NET 里映射为 WPF 的 Rect[]（物理像素）。
            Rect[]? rectangles;
            try
            {
                rectangles = range.GetBoundingRectangles();
            }
            catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException)
            {
                continue;
            }
            if (rectangles is null)
            {
                continue;
            }

            foreach (var rectangle in rectangles)
            {
                if (rectangle.Width <= 0 || rectangle.Height <= 0)
                {
                    continue;
                }
                found = true;
                left = Math.Min(left, rectangle.Left);
                top = Math.Min(top, rectangle.Top);
                right = Math.Max(right, rectangle.Right);
                bottom = Math.Max(bottom, rectangle.Bottom);
            }
        }

        if (!found)
        {
            return null;
        }
        return new NativeRect((int)Math.Floor(left), (int)Math.Floor(top), (int)Math.Ceiling(right), (int)Math.Ceiling(bottom));
    }

    private static NativeRect MouseAnchor(NativePoint? preferredAnchor)
    {
        var point = preferredAnchor ?? (NativeMethods.GetCursorPos(out var cursor) ? cursor : default);
        return new NativeRect(point.X, point.Y, point.X + 1, point.Y + 1);
    }

    /// <summary>
    /// 兜底：模拟 Ctrl+C，从剪贴板读取选中文本；无论成功与否都尽量恢复原剪贴板内容。
    /// 剪贴板只能在 UI 线程（STA）上访问，所以这个方法必须在 UI 线程上调用。
    /// </summary>
    private static async Task<SelectionCapture?> CaptureViaCopyAsync(
        NativePoint? preferredAnchor,
        CancellationToken cancellationToken,
        ForegroundApp? expectedApp = null,
        SelectionTranslationTrace? trace = null,
        bool includeFormatting = true)
    {
        if (isCopyFallbackActive)
        {
            trace?.Log("富文本：已有复制任务，跳过本次复制");
            return null;
        }

        if (GetForegroundApp() is not { } app || !FallbackProcessNames.Contains(app.ProcessName))
        {
            return null;
        }
        if (expectedApp is { } expected && (app.Window != expected.Window || app.ProcessId != expected.ProcessId))
        {
            return null;
        }

        isCopyFallbackActive = true;
        Task? restoreTask = null;
        try
        {
            var snapshotStarted = Stopwatch.GetTimestamp();
            var snapshot = TakeClipboardSnapshot();
            var snapshotElapsed = FrameworkCompat.GetElapsedTime(snapshotStarted);
            trace?.Log($"富文本：剪贴板快照完成，成功={snapshot is not null}", snapshotStarted);
            if (snapshotElapsed > TimeSpan.FromMilliseconds(500))
            {
                AppLog.Info($"剪贴板快照耗时 {snapshotElapsed.TotalMilliseconds:F0} ms，成功={snapshot is not null}。");
            }
            var previousSequence = NativeMethods.GetClipboardSequenceNumber();
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsForegroundApp(app))
            {
                return null;
            }
            var sendStarted = Stopwatch.GetTimestamp();
            SendCopyShortcut();
            trace?.Log("富文本：发送复制快捷键完成", sendStarted);
            var waitStarted = Stopwatch.GetTimestamp();

            ClipboardContent content = default;
            uint copiedSequence = 0;
            for (var attempt = 0; attempt < 12; attempt++)
            {
                try
                {
                    await Task.Delay(25, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return null;
                }

                if (NativeMethods.GetClipboardSequenceNumber() == previousSequence)
                {
                    continue;
                }

                trace?.Log("富文本：等待复制完成", waitStarted);
                var readStarted = Stopwatch.GetTimestamp();
                content = await ReadClipboardAsync(includeFormatting);
                trace?.Log("富文本：读取剪贴板格式完成", readStarted);
                // 读取延迟渲染的格式也可能改变序列号，所以读完再记录。
                copiedSequence = NativeMethods.GetClipboardSequenceNumber();
                break;
            }
            if (copiedSequence == 0) trace?.Log("富文本：等待复制结束，未检测到剪贴板变化", waitStarted);

            // 只在剪贴板仍然是我们刚写入的复制结果时恢复，避免覆盖用户期间的新复制。
            if (copiedSequence != 0 && NativeMethods.GetClipboardSequenceNumber() == copiedSequence && snapshot is not null)
            {
                restoreTask = RestoreClipboardSnapshotAsync(snapshot, copiedSequence, trace);
            }
            else trace?.Log("富文本：未恢复剪贴板（复制未完成、快照不可用或剪贴板已变化）");

            if (content.Text is null || content.Text.Length == 0)
            {
                return null;
            }
            var text = content.Text.Trim();
            if (text.Length == 0 || TextMetrics.Count(text) > MaximumTextLength)
            {
                return null;
            }
            var htmlStarted = Stopwatch.GetTimestamp();
            var htmlDocument = includeFormatting ? HtmlRichText.Parse(content.Html) : null;
            if (htmlDocument is not null)
            {
                var htmlText = string.Join("\n", RichTextWalker.Walk(htmlDocument).Select(paragraph => paragraph.Text)).Trim();
                var copiedContent = string.Concat(text.Where(character => !char.IsWhiteSpace(character) && character != '#'));
                var htmlContent = string.Concat(htmlText.Where(character => !char.IsWhiteSpace(character) && character != '#'));
                if (htmlText.Length > 0 && copiedContent == htmlContent)
                {
                    text = htmlText;
                }
            }
            trace?.Log($"富文本：HTML 解析与文本核对完成，含 HTML={content.Html is not null}", htmlStarted);
            var formatStarted = Stopwatch.GetTimestamp();
            var formattedText = includeFormatting ? SelectionRichText.MarkdownFromRichText(content.Rtf, content.Html, text) : null;
            trace?.Log($"富文本：格式转换完成，含 RTF={content.Rtf is not null}，生成格式={formattedText is not null}", formatStarted);
            return new SelectionCapture(text, MouseAnchor(preferredAnchor), formattedText, app.Window, app.ProcessId);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // 兜底读取本身失败（剪贴板异常、富文本解析异常等）时按“没有读到”处理。
            AppLog.Error("模拟复制读取选区失败", error);
            return null;
        }
        finally
        {
            if (restoreTask is null) isCopyFallbackActive = false;
            else _ = ReleaseCopyLockAfterRestoreAsync(restoreTask);
        }
    }

    private static async Task ReleaseCopyLockAfterRestoreAsync(Task restoreTask)
    {
        try { await restoreTask; }
        catch (Exception error) when (error is not OutOfMemoryException) { AppLog.Error("剪贴板恢复任务失败", error); }
        finally { isCopyFallbackActive = false; }
    }

    private static void SendCopyShortcut()
    {
        const ushort VK_CONTROL = 0x11;
        const ushort VK_C = 0x43;
        var inputs = new[]
        {
            KeyboardInput(VK_CONTROL, up: false),
            KeyboardInput(VK_C, up: false),
            KeyboardInput(VK_C, up: true),
            KeyboardInput(VK_CONTROL, up: true),
        };
        _ = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static NativeMethods.INPUT KeyboardInput(ushort virtualKey, bool up)
    {
        var input = new NativeMethods.INPUT { type = NativeMethods.INPUT_KEYBOARD };
        input.u.ki.wVk = virtualKey;
        input.u.ki.dwFlags = up ? NativeMethods.KEYEVENTF_KEYUP : 0;
        return input;
    }

    /// <summary>
    /// 读取剪贴板文本与富文本。剪贴板经常被别的进程短暂占用（浏览器复制 HTML 时尤其明显），
    /// 这里重试若干次；任何失败都返回空内容而**不抛异常**：
    /// 调用方是 fire-and-forget 的路径，异常抛出去会导致划词结果面板停在空白状态。
    /// </summary>
    private static async Task<ClipboardContent> ReadClipboardAsync(bool includeFormatting = true)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                var dataObject = Clipboard.GetDataObject();
                if (dataObject is null)
                {
                    return default;
                }
                return new ClipboardContent(
                    dataObject.GetData(DataFormats.UnicodeText) as string,
                    includeFormatting ? dataObject.GetData(DataFormats.Rtf) as string : null,
                    includeFormatting ? dataObject.GetData(DataFormats.Html) as string : null);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (attempt == 5)
                {
                    AppLog.Error("读取剪贴板失败", error);
                    return default;
                }
                // 剪贴板被其他进程占用，稍后重试。
                try
                {
                    await Task.Delay(20);
                }
                catch (Exception delayError) when (delayError is not OutOfMemoryException)
                {
                    return default;
                }
            }
        }
        return default;
    }

    /// <summary>
    /// 模拟复制前把剪贴板里每个格式的数据读成快照，之后据此恢复。
    /// 个别格式读取失败（延迟渲染、属主已退出）时跳过，不影响其余格式。
    /// </summary>
    private static List<(string Format, object Data)>? TakeClipboardSnapshot()
    {
        try
        {
            var dataObject = Clipboard.GetDataObject();
            if (dataObject is null)
            {
                return null;
            }

            var items = new List<(string Format, object Data)>();
            foreach (var format in dataObject.GetFormats())
            {
                try
                {
                    if (dataObject.GetData(format) is { } data)
                    {
                        items.Add((format, data));
                    }
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    // 单个格式读不出来就放弃这个格式。
                }
            }
            return items.Count > 0 ? items : null;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            return null;
        }
    }

    private static Task RestoreClipboardSnapshotAsync(List<(string Format, object Data)> snapshot, uint expectedSequence, SelectionTranslationTrace? trace)
    {
        var completion = new TaskCompletionSource<bool>();
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                var started = Stopwatch.GetTimestamp();
                try
                {
                    var dataObject = new System.Windows.Forms.DataObject();
                    foreach (var (format, data) in snapshot) dataObject.SetData(format, data);
                    trace?.Log($"剪贴板恢复：准备数据完成，格式数={snapshot.Count}", started);
                    var writeStarted = Stopwatch.GetTimestamp();
                    var result = await ClipboardRestoreRetry.RunAsync(expectedSequence,
                        NativeMethods.GetClipboardSequenceNumber,
                        () => System.Windows.Forms.Clipboard.SetDataObject(dataObject, false, 0, 0),
                        milliseconds => Task.Delay(milliseconds));
                    if (result.Status == ClipboardRestoreStatus.Restored)
                    {
                        var comData = (System.Runtime.InteropServices.ComTypes.IDataObject)dataObject;
                        var ownSequence = NativeMethods.GetClipboardSequenceNumber();
                        if (OleIsCurrentClipboard(comData) != 0)
                            result = new ClipboardRestoreResult(ClipboardRestoreStatus.Changed, result.Attempts);
                        else
                        {
                            var flushStarted = Stopwatch.GetTimestamp();
                            result = await ClipboardRestoreRetry.RunAsync(ownSequence,
                                NativeMethods.GetClipboardSequenceNumber,
                                () =>
                                {
                                    if (OleIsCurrentClipboard(comData) != 0)
                                        throw new InvalidOperationException("剪贴板所有权已变化。");
                                    var hr = OleFlushClipboard();
                                    if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                                },
                                milliseconds => Task.Delay(milliseconds));
                            trace?.Log($"剪贴板恢复：持久化阶段结束，状态={result.Status}", flushStarted);
                        }
                    }
                    var message = result.Status switch
                    {
                        ClipboardRestoreStatus.Restored => "成功",
                        ClipboardRestoreStatus.Changed => "剪贴板已变化，已停止",
                        _ => $"失败（{result.Error?.GetType().Name}，HRESULT=0x{result.Error?.HResult:X8}）"
                    };
                    trace?.Log($"剪贴板恢复：{message}，尝试 {result.Attempts} 次", writeStarted);
                    if (trace is null && result.Status == ClipboardRestoreStatus.Failed && result.Error is not null)
                        AppLog.Error("恢复剪贴板失败", result.Error);
                    completion.TrySetResult(result.Status == ClipboardRestoreStatus.Restored);
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    trace?.Log($"剪贴板恢复：准备或写入失败（{error.GetType().Name}，HRESULT=0x{error.HResult:X8}）", started);
                    AppLog.Error("恢复剪贴板失败", error);
                    completion.TrySetResult(false);
                }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
        }) { IsBackground = true, Name = "DoubaoTranslate.ClipboardRestore" };
        thread.SetApartmentState(ApartmentState.STA);
        try
        {
            thread.Start();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            AppLog.Error("启动剪贴板恢复线程失败", error);
            completion.TrySetResult(false);
        }
        return completion.Task;
    }

    [DllImport("ole32.dll")]
    private static extern int OleIsCurrentClipboard([MarshalAs(UnmanagedType.Interface)] System.Runtime.InteropServices.ComTypes.IDataObject dataObject);

    [DllImport("ole32.dll")]
    private static extern int OleFlushClipboard();
}
