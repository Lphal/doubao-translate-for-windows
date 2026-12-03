using System;
using System.Runtime.InteropServices;

namespace DoubaoTranslate.Native;

/// <summary>
/// 全局低级鼠标钩子，对应 Mac 版的 <c>NSEvent.addGlobalMonitorForEvents</c>。
/// 回调在安装钩子的线程（UI 线程）上执行，所以只做转发，不做任何耗时操作。
/// </summary>
public sealed class LowLevelMouseHook : IDisposable
{
    private NativeMethods.HookProc? callback;

    private IntPtr hook;

    private bool installed;

    public bool IsInstalled => installed;

    /// <summary>参数：消息（WM_LBUTTONDOWN / WM_LBUTTONUP）与物理像素坐标。</summary>
    public event Action<int, NativePoint>? Message;

    public void Install()
    {
        if (installed)
        {
            return;
        }

        callback = OnHookCalled;
        hook = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_MOUSE_LL,
            callback,
            NativeMethods.GetModuleHandle(null),
            0);
        installed = hook != IntPtr.Zero;
    }

    private IntPtr OnHookCalled(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var data = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
            Message?.Invoke(wParam.ToInt32(), data.pt);
        }
        return NativeMethods.CallNextHookEx(hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (installed)
        {
            NativeMethods.UnhookWindowsHookEx(hook);
            installed = false;
            hook = IntPtr.Zero;
        }
        callback = null;
    }
}
