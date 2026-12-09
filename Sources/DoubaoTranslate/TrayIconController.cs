using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using DoubaoTranslate.Native;
using DoubaoTranslateCore;
using H.NotifyIcon;
using H.NotifyIcon.Core;

namespace DoubaoTranslate;

/// <summary>托盘图标与菜单，对应 Mac 版的 MenuBarExtra + MenuContentView。</summary>
public sealed class TrayIconController : IDisposable
{
    private readonly AppModel model = AppModel.Shared;

    private readonly TaskbarIcon tray;

    private readonly System.Drawing.Icon? trayIcon;

    private readonly TextBlock accountLabel;

    private readonly MenuItem accountItem;

    private TrayIconController(RuntimeCoordinator coordinator)
    {
        accountLabel = new TextBlock { Text = "登录豆包…" };
        accountItem = CreateItem(Icons.Contact, accountLabel, () => coordinator.ShowAccount());

        var menu = new ContextMenu
        {
            Style = (Style)Application.Current.FindResource("AppContextMenuStyle"),
        };
        menu.Items.Add(CreateItem(Icons.OpenWindow, "打开翻译窗口", coordinator.OpenMainWindow));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateItem(Icons.SelectAll, "翻译当前选区", coordinator.TranslateCurrentSelection));
        menu.Items.Add(CreateItem(Icons.Paste, "翻译剪贴板", coordinator.TranslateClipboard));
        menu.Items.Add(new Separator());
        menu.Items.Add(accountItem);
        menu.Items.Add(CreateItem(Icons.Settings, "设置…", coordinator.OpenSettings));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateItem(Icons.PowerButton, "退出豆包翻译", coordinator.Exit));

        tray = new TaskbarIcon
        {
            ToolTipText = "豆包翻译",
            ContextMenu = menu,
            // 右键才弹菜单；左键直接打开主窗口（与 Mac 版菜单栏图标一致）。
            MenuActivation = PopupActivationMode.RightClick,
        };

        // 按系统推荐的小图标尺寸（16/24/32…）从多尺寸 ICO 里取对应帧，
        // 否则 WPF 的 IconSource 会先解码某一帧再缩放，托盘里会发虚。
        trayIcon = LoadTrayIcon();
        if (trayIcon is not null)
        {
            tray.Icon = trayIcon;
        }
        else
        {
            tray.IconSource = new BitmapImage(new Uri("pack://application:,,,/DoubaoTranslate;component/Assets/app.ico"));
        }

        tray.TrayLeftMouseUp += (_, _) => coordinator.OpenMainWindow();

        // TaskbarIcon 是 FrameworkElement，不挂在视觉树里时不会自动创建图标，
        // 必须显式创建，否则托盘里没有入口（也关不掉应用）。
        tray.ForceCreate(false);

        model.PropertyChanged += OnModelPropertyChanged;
        UpdateAccount();
    }

    public static TrayIconController Create(RuntimeCoordinator coordinator) => new(coordinator);

    private static System.Drawing.Icon? LoadTrayIcon()
    {
        try
        {
            var resource = Application.GetResourceStream(
                new Uri("pack://application:,,,/DoubaoTranslate;component/Assets/app.ico"));
            if (resource?.Stream is { } stream)
            {
                using (stream)
                {
                    var size = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSMICON);
                    if (size <= 0)
                    {
                        size = 16;
                    }
                    using var best = new System.Drawing.Icon(stream, size, size);
                    return (System.Drawing.Icon)best.Clone();
                }
            }
        }
        catch (Exception error) when (error is IOException or ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            AppLog.Error("加载托盘图标失败", error);
        }

        try
        {
            var path = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrEmpty(path))
            {
                return System.Drawing.Icon.ExtractAssociatedIcon(path);
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException)
        {
            AppLog.Error("提取应用图标失败", error);
        }
        return null;
    }

    private static MenuItem CreateItem(string glyph, string title, Action onClick) =>
        CreateItem(glyph, new TextBlock { Text = title }, onClick);

    /// <summary>
    /// 图标走 MenuItem.Icon，由 AppMenuItemStyle 的图标列统一控制间距与对齐；
    /// 直接塞进 Header 的横向 StackPanel 会没有间隙、也无法跨项对齐。
    /// </summary>
    private static MenuItem CreateItem(string glyph, TextBlock label, Action onClick)
    {
        var item = new MenuItem
        {
            Header = label,
            Icon = Icons.Glyph(glyph, 13),
            Style = (Style)Application.Current.FindResource("AppMenuItemStyle"),
        };
        item.Click += (_, _) => onClick();
        return item;
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.IsSignedIn))
        {
            UpdateAccount();
        }
    }

    private void UpdateAccount()
    {
        accountLabel.Text = model.IsSignedIn ? "豆包账号" : "登录豆包…";
    }

    public void Dispose()
    {
        model.PropertyChanged -= OnModelPropertyChanged;
        tray.Dispose();
        trayIcon?.Dispose();
    }
}
