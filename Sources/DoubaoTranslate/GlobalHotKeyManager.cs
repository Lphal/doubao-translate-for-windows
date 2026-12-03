using System;
using DoubaoTranslate.Native;
using DoubaoTranslateCore;

namespace DoubaoTranslate;

/// <summary>
/// 全局快捷键，对应 Mac 版基于 Carbon 的 GlobalHotKeyManager。
/// 快捷键注册在消息窗口上，通过 WM_HOTKEY 触发。
/// </summary>
public sealed class GlobalHotKeyManager : IDisposable
{
    private const int WM_HOTKEY = 0x0312;

    private const int HotKeyID = 0xDB71;

    private const uint MOD_ALT = 0x0001;

    private const uint MOD_CONTROL = 0x0002;

    private const uint MOD_SHIFT = 0x0004;

    private const uint MOD_NOREPEAT = 0x4000;

    private readonly MessageWindow window;

    private bool registered;

    public GlobalHotKeyManager()
    {
        window = new MessageWindow("DoubaoTranslate.HotKeyWindow");
        window.MessageReceived += OnMessageReceived;
    }

    public event Action? Pressed;

    public void Register(GlobalShortcutOption option)
    {
        Unregister();
        var descriptor = Descriptor(option);
        if (descriptor is null)
        {
            return;
        }

        var (virtualKey, modifiers) = descriptor.Value;
        registered = NativeMethods.RegisterHotKey(window.Handle, HotKeyID, modifiers | MOD_NOREPEAT, virtualKey);
    }

    /// <summary>
    /// Mac 的 ⌥D / ⌃⌥T / ⇧⌘T 在 Windows 上对应 Alt+D / Ctrl+Alt+T / Ctrl+Shift+T。
    /// </summary>
    private static (uint VirtualKey, uint Modifiers)? Descriptor(GlobalShortcutOption option) => option switch
    {
        GlobalShortcutOption.OptionD => ((uint)0x44, MOD_ALT),
        GlobalShortcutOption.ControlOptionT => ((uint)0x54, MOD_CONTROL | MOD_ALT),
        GlobalShortcutOption.CommandShiftT => ((uint)0x54, MOD_CONTROL | MOD_SHIFT),
        _ => null,
    };

    private void OnMessageReceived(int message, IntPtr wParam, IntPtr lParam)
    {
        if (message == WM_HOTKEY && wParam.ToInt32() == HotKeyID)
        {
            Pressed?.Invoke();
        }
    }

    private void Unregister()
    {
        if (registered)
        {
            NativeMethods.UnregisterHotKey(window.Handle, HotKeyID);
            registered = false;
        }
    }

    public void Dispose()
    {
        Unregister();
        window.MessageReceived -= OnMessageReceived;
        window.Dispose();
    }
}
