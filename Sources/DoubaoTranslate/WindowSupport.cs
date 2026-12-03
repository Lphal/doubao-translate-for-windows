using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DoubaoTranslate.Native;

namespace DoubaoTranslate;

/// <summary>无边框浮窗所需的窗口支持：不抢焦点、按住拖动。</summary>
public static class WindowSupport
{
    public static readonly DependencyProperty IsDragAreaProperty = DependencyProperty.RegisterAttached(
        "IsDragArea",
        typeof(bool),
        typeof(WindowSupport),
        new PropertyMetadata(false, OnIsDragAreaChanged));

    public static bool GetIsDragArea(DependencyObject element) => (bool)element.GetValue(IsDragAreaProperty);

    /// <summary>
    /// 把元素标记为拖拽区：按住可移动窗口。只应放在没有交互控件的区域上；
    /// 即使控件落在同一区域，点击控件本身也不会变成拖拽。
    /// </summary>
    public static void SetIsDragArea(DependencyObject element, bool value) => element.SetValue(IsDragAreaProperty, value);

    /// <summary>
    /// 让窗口在显示和点击时都不激活（对应 NSPanel 的 nonactivatingPanel），
    /// 避免抢走原应用的焦点。
    /// </summary>
    public static void MakeNonActivating(Window window)
    {
        window.ShowActivated = false;
        window.SourceInitialized += OnSourceInitialized;
    }

    private static void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is not Window window)
        {
            return;
        }

        var handle = new WindowInteropHelper(window).Handle;
        var style = NativeMethods.GetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE).ToInt64();
        style |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW;
        NativeMethods.SetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE, new IntPtr(style));

        HwndSource.FromHwnd(handle)?.AddHook(OnWindowMessage);
    }

    private static IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return (IntPtr)NativeMethods.MA_NOACTIVATE;
        }
        return IntPtr.Zero;
    }

    public static IntPtr GetHandle(Window window) => new WindowInteropHelper(window).Handle;

    /// <summary>
    /// 把窗口收进所在显示器的工作区（对应 macOS 的 clampedOrigin）。
    /// CenterOwner 在有多个显示器、窗口尺寸较大时可能把窗口放到屏幕外，这里兜底修正。
    /// </summary>
    public static void ClampToWorkArea(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !NativeMethods.GetWindowRect(handle, out var physical))
        {
            return;
        }

        var monitor = MonitorGeometry.FromPhysicalRect(physical);
        var scale = MonitorGeometry.DpiScaleForWindow(handle);
        var work = monitor.WorkArea;
        var margin = (int)Math.Round(8 * scale);

        var width = Math.Min(physical.Width, work.Width - margin * 2);
        var height = Math.Min(physical.Height, work.Height - margin * 2);
        var left = Math.Min(
            Math.Max(physical.Left, work.Left + margin),
            work.Right - width - margin);
        var top = Math.Min(
            Math.Max(physical.Top, work.Top + margin),
            work.Bottom - height - margin);

        if (width != physical.Width)
        {
            window.Width = Math.Max(window.MinWidth, width / scale);
        }
        if (height != physical.Height)
        {
            window.Height = Math.Max(window.MinHeight, height / scale);
        }
        if (left != physical.Left || top != physical.Top)
        {
            // WPF 用窗口当前 DPI 把 Left/Top 换算成物理像素。
            window.Left = left / scale;
            window.Top = top / scale;
        }
    }

    /// <summary>窗口当前所在显示器的 DPI 缩放比例（1.0 表示 96 DPI）。</summary>
    public static double GetDpiScale(Window window) => MonitorGeometry.DpiScaleForWindow(GetHandle(window));

    private static void OnIsDragAreaChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        if (dependencyObject is not UIElement element)
        {
            return;
        }

        if ((bool)e.NewValue)
        {
            element.PreviewMouseLeftButtonDown += BeginDrag;
        }
        else
        {
            element.PreviewMouseLeftButtonDown -= BeginDrag;
        }
    }

    private static void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveSource(e.OriginalSource))
        {
            return;
        }

        var window = Window.GetWindow((UIElement)sender);
        if (window is null)
        {
            return;
        }

        // 借用系统的标题栏拖动循环：对不激活的窗口同样有效，松手后窗口落在鼠标位置。
        NativeMethods.ReleaseCapture();
        NativeMethods.SendMessage(
            new WindowInteropHelper(window).Handle,
            NativeMethods.WM_NCLBUTTONDOWN,
            (IntPtr)NativeMethods.HTCAPTION,
            IntPtr.Zero);
        e.Handled = true;
    }

    private static bool IsInteractiveSource(object source)
    {
        DependencyObject? current = source as DependencyObject;
        while (current is not null)
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase or
                System.Windows.Controls.Primitives.ToggleButton or
                System.Windows.Controls.TextBox or
                System.Windows.Controls.RichTextBox)
            {
                return true;
            }
            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }
        return false;
    }
}
