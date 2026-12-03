using System;
using System.Windows.Interop;

namespace DoubaoTranslate.Native;

/// <summary>
/// 仅用于接收消息的不可见窗口（父窗口为 HWND_MESSAGE），
/// 承载全局快捷键的 WM_HOTKEY 等不需要界面的消息。
/// </summary>
public sealed class MessageWindow : IDisposable
{
    private const int HWND_MESSAGE = -3;

    private readonly HwndSource source;

    public MessageWindow(string name)
    {
        var parameters = new HwndSourceParameters(name)
        {
            ParentWindow = new IntPtr(HWND_MESSAGE),
            Width = 0,
            Height = 0,
        };
        source = new HwndSource(parameters);
        source.AddHook(Hook);
    }

    public event Action<int, IntPtr, IntPtr>? MessageReceived;

    public IntPtr Handle => source.Handle;

    private IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        MessageReceived?.Invoke(message, wParam, lParam);
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        source.RemoveHook(Hook);
        source.Dispose();
    }
}
