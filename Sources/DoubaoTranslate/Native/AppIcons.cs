using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DoubaoTranslate.Native;

/// <summary>提取程序图标（对应 Mac 版黑名单行里 NSWorkspace.icon(forFile:)）。</summary>
public static class AppIcons
{
    /// <summary>取可执行文件的小图标；路径未知时退回到系统通用的程序图标。</summary>
    public static ImageSource? ForExecutable(string? path)
    {
        var info = new NativeMethods.SHFILEINFOW();
        var flags = NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_SMALLICON;
        if (path is null || path.Length == 0)
        {
            path = "app.exe";
            flags |= NativeMethods.SHGFI_USEFILEATTRIBUTES;
        }

        var size = (uint)Marshal.SizeOf<NativeMethods.SHFILEINFOW>();
        _ = NativeMethods.SHGetFileInfoW(path, NativeMethods.FILE_ATTRIBUTE_NORMAL, ref info, size, flags);
        if (info.hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                info.hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            NativeMethods.DestroyIcon(info.hIcon);
        }
    }
}
