using System;
using System.Windows;
using DoubaoTranslate.Native;
using DoubaoTranslate.Views;

namespace DoubaoTranslate;

/// <summary>
/// 划词气泡与结果浮窗的创建、显示、隐藏和定位，对应 Mac 版的 SelectionPanels。
/// Mac 版坐标系原点在左下角，这里的几何计算全部换算成了左上角原点（WPF 与 Win32 一致）。
/// 所有成员在 UI 线程调用。
/// </summary>
public sealed class SelectionPanels
{
    private const double ScreenMargin = 8;

    private readonly SelectionBubbleWindow bubblePanel;

    private readonly SelectionResultWindow resultPanel;

    private readonly IntPtr bubbleHandle;

    private readonly IntPtr resultHandle;

    private SelectionCapture? currentCapture;

    public SelectionPanels()
    {
        bubblePanel = new SelectionBubbleWindow();
        bubblePanel.Clicked += (_, _) =>
        {
            if (currentCapture is { } capture)
            {
                OnTranslateRequested?.Invoke(capture);
            }
        };

        resultPanel = new SelectionResultWindow();
        resultPanel.CloseRequested += (_, _) => resultPanel.Hide();
        resultPanel.LayoutChanged += (_, _) => KeepResultOnScreen();

        // 提前创建句柄：定位需要按窗口所在显示器的 DPI 换算坐标。
        _ = WindowSupport.GetHandle(bubblePanel);
        bubbleHandle = new System.Windows.Interop.WindowInteropHelper(bubblePanel).EnsureHandle();
        resultHandle = new System.Windows.Interop.WindowInteropHelper(resultPanel).EnsureHandle();
    }

    public event Action<SelectionCapture>? OnTranslateRequested;

    public bool IsBubbleVisible => bubblePanel.IsVisible;

    public bool IsResultVisible => resultPanel.IsVisible;

    public bool IsResultPinned => resultPanel.IsPinned;

    public void ShowBubble(SelectionCapture capture, NativePoint mouseLocation)
    {
        currentCapture = capture;
        var scale = WindowSupport.GetDpiScale(bubblePanel);
        var mouseAnchor = new NativeRect(mouseLocation.X, mouseLocation.Y, mouseLocation.X + 1, mouseLocation.Y + 1);
        var anchor = ToDip(mouseAnchor, scale);
        var size = new Size(bubblePanel.Width, bubblePanel.Height);
        var origin = BubbleOrigin(anchor, size, WorkAreaInDip(mouseAnchor, scale));
        Move(bubblePanel, origin, scale);
        if (!bubblePanel.IsVisible)
        {
            bubblePanel.Show();
        }
    }

    /// <summary>先按当前内容确定初始尺寸（通常为加载态），结果返回后窗口再随内容撑高。</summary>
    public void ShowResult(NativeRect anchor)
    {
        var scale = WindowSupport.GetDpiScale(resultPanel);
        var size = new Size(
            resultPanel.ActualWidth > 0 ? resultPanel.ActualWidth : resultPanel.Width,
            resultPanel.ActualHeight > 0 ? resultPanel.ActualHeight : 320);
        // 选区下方留 8pt，左对齐。
        var origin = Clamp(ToDip(anchor, scale).BottomLeft + new Vector(0, ScreenMargin), size, WorkAreaInDip(anchor, scale));
        Move(resultPanel, origin, scale);
        if (!resultPanel.IsVisible)
        {
            resultPanel.Show();
        }
    }

    /// <summary>内容高度变化时调整面板：顶边保持不动向下伸展，并确保不超出屏幕。</summary>
    public void KeepResultOnScreen()
    {
        if (!resultPanel.IsVisible)
        {
            return;
        }

        var handle = WindowSupport.GetHandle(resultPanel);
        if (handle == IntPtr.Zero || !NativeMethods.GetWindowRect(handle, out var physical))
        {
            return;
        }

        var monitor = MonitorGeometry.FromPhysicalRect(physical);
        var scale = WindowSupport.GetDpiScale(resultPanel);
        var work = new Rect(
            monitor.WorkArea.Left / scale,
            monitor.WorkArea.Top / scale,
            monitor.WorkArea.Width / scale,
            monitor.WorkArea.Height / scale);
        var size = new Size(resultPanel.ActualWidth, resultPanel.ActualHeight);
        var origin = Clamp(new Point(physical.Left / scale, physical.Top / scale), size, work);
        if (Math.Abs(origin.X - resultPanel.Left) >= 0.5 || Math.Abs(origin.Y - resultPanel.Top) >= 0.5)
        {
            resultPanel.Left = origin.X;
            resultPanel.Top = origin.Y;
        }
    }

    public void HideBubble()
    {
        bubblePanel.Hide();
        currentCapture = null;
    }

    public void HideResult() => resultPanel.Hide();

    public void HideAll()
    {
        bubblePanel.Hide();
        resultPanel.Hide();
        currentCapture = null;
    }

    public bool Contains(NativePoint point) =>
        Contains(bubblePanel, point) || Contains(resultPanel, point);

    // 在钩子线程记录事件发生时的窗口位置，避免 UI 线程处理事件前窗口已被隐藏或移动。
    public bool ContainsAtMouseEvent(NativePoint point) =>
        ContainsVisibleHandle(bubbleHandle, point) || ContainsVisibleHandle(resultHandle, point);

    private static bool ContainsVisibleHandle(IntPtr handle, NativePoint point) =>
        NativeMethods.IsWindowVisible(handle) && NativeMethods.GetWindowRect(handle, out var bounds) && bounds.Contains(point);

    public bool IsPanelWindow(Window window) => ReferenceEquals(window, bubblePanel) || ReferenceEquals(window, resultPanel);

    private static bool Contains(Window window, NativePoint point)
    {
        if (!window.IsVisible)
        {
            return false;
        }
        var handle = WindowSupport.GetHandle(window);
        return handle != IntPtr.Zero && NativeMethods.GetWindowRect(handle, out var bounds) && bounds.Contains(point);
    }

    private static Rect ToDip(NativeRect physical, double scale) => new Rect(
        physical.Left / scale,
        physical.Top / scale,
        physical.Width / scale,
        physical.Height / scale);

    /// <summary>
    /// 把窗口左上角放到指定的 DIP 坐标。WPF 用窗口所在显示器的缩放把 Left/Top 换算成物理像素，
    /// 这里用同一比例换算，保证落点精确。
    /// </summary>
    private static void Move(Window window, Point originDip, double scale)
    {
        var physicalX = Math.Round(originDip.X * scale);
        var physicalY = Math.Round(originDip.Y * scale);
        window.Left = physicalX / scale;
        window.Top = physicalY / scale;
    }

    /// <summary>锚点所在显示器的工作区，换算成 DIP（与窗口使用同一缩放比例）。</summary>
    private static Rect WorkAreaInDip(NativeRect anchor, double scale) =>
        ToDip(MonitorGeometry.FromPhysicalRect(anchor).WorkArea, scale);

    private static Point Clamp(Point origin, Size size, Rect work)
    {
        var minimumX = work.Left + ScreenMargin;
        var minimumY = work.Top + ScreenMargin;
        var x = Math.Min(Math.Max(origin.X, minimumX), Math.Max(minimumX, work.Right - size.Width - ScreenMargin));
        var y = Math.Min(Math.Max(origin.Y, minimumY), Math.Max(minimumY, work.Bottom - size.Height - ScreenMargin));
        return new Point(x, y);
    }

    /// <summary>
    /// 气泡位置：默认在选区下方居中；下方放不下改到选区上方；
    /// 仍与选区重叠则放到选区右侧垂直居中。点状锚点（鼠标位置）时放在其右下方。
    /// </summary>
    private static Point BubbleOrigin(Rect anchor, Size size, Rect work)
    {
        const double gap = 9;

        double x;
        double y;
        if (anchor.Width <= 1)
        {
            x = anchor.X + gap;
            y = anchor.Y + gap;
        }
        else
        {
            x = anchor.Left + anchor.Width / 2 - size.Width / 2;
            y = anchor.Bottom + gap;
            if (y + size.Height > work.Bottom - ScreenMargin)
            {
                y = anchor.Top - size.Height - gap;
            }
        }

        var proposed = new Rect(new Point(x, y), size);
        if (proposed.IntersectsWith(new Rect(anchor.Left - 2, anchor.Top - 2, anchor.Width + 4, anchor.Height + 4)))
        {
            x = anchor.Right + gap;
            y = anchor.Top + anchor.Height / 2 - size.Height / 2;
        }
        return Clamp(new Point(x, y), size, work);
    }
}
