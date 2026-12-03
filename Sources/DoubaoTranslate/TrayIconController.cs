using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using DoubaoTranslateCore;
using H.NotifyIcon;
using H.NotifyIcon.Core;

namespace DoubaoTranslate;

/// <summary>托盘图标与菜单，对应 Mac 版的 MenuBarExtra + MenuContentView。</summary>
public sealed class TrayIconController : IDisposable
{
    private readonly AppModel model = AppModel.Shared;

    private readonly TaskbarIcon tray;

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
        menu.Items.Add(CreateItem(Icons.ChromeBackToWindow, "打开翻译窗口", coordinator.OpenMainWindow));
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
            // 与 macOS 菜单栏同理使用品牌图标（豆包头像）。
            IconSource = new BitmapImage(new Uri("pack://application:,,,/DoubaoTranslate;component/Assets/app.ico")),
            ToolTipText = "豆包翻译",
            ContextMenu = menu,
            // Mac 版点菜单栏标签直接出菜单，这里左右键都弹菜单。
            MenuActivation = PopupActivationMode.LeftOrRightClick,
        };

        // TaskbarIcon 是 FrameworkElement，不挂在视觉树里时不会自动创建图标，
        // 必须显式创建，否则托盘里没有入口（也关不掉应用）。
        tray.ForceCreate(false);

        model.PropertyChanged += OnModelPropertyChanged;
        UpdateAccount();
    }

    public static TrayIconController Create(RuntimeCoordinator coordinator) => new(coordinator);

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
    }
}
