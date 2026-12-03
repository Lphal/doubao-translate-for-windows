using System;
using System.Runtime.InteropServices;

namespace DoubaoTranslate.Native;

/// <summary>一台显示器的几何信息；坐标为物理像素。</summary>
public sealed record MonitorInfo(NativeRect Bounds, NativeRect WorkArea);

public static class MonitorGeometry
{
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    public static MonitorInfo FromPhysicalPoint(NativePoint point) =>
        Describe(NativeMethods.MonitorFromPoint(point, MONITOR_DEFAULTTONEAREST));

    public static MonitorInfo FromPhysicalRect(NativeRect rect) =>
        FromPhysicalPoint(new NativePoint(
            (Math.Min(rect.Left, rect.Right) + Math.Max(rect.Left, rect.Right)) / 2,
            (Math.Min(rect.Top, rect.Bottom) + Math.Max(rect.Top, rect.Bottom)) / 2));

    public static MonitorInfo Primary() => FromPhysicalPoint(new NativePoint(0, 0));

    /// <summary>
    /// 窗口所在显示器的缩放比例（1.0 表示 96 DPI）。
    /// 必须用 GetDpiForWindow：GetDpiForMonitor 对 PerMonitorV2 进程固定返回 96。
    /// </summary>
    public static double DpiScaleForWindow(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
        {
            var dpi = NativeMethods.GetDpiForWindow(hwnd);
            if (dpi > 0)
            {
                return dpi / 96.0;
            }
        }
        return 1.0;
    }

    private static MonitorInfo Describe(IntPtr monitor)
    {
        if (monitor == IntPtr.Zero)
        {
            return new MonitorInfo(new NativeRect(0, 0, 1920, 1080), new NativeRect(0, 0, 1920, 1040));
        }

        var info = new NativeMethods.MONITORINFO
        {
            cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>(),
        };
        if (!NativeMethods.GetMonitorInfoW(monitor, ref info))
        {
            return new MonitorInfo(new NativeRect(0, 0, 1920, 1080), new NativeRect(0, 0, 1920, 1040));
        }
        return new MonitorInfo(info.rcMonitor, info.rcWork);
    }
}
