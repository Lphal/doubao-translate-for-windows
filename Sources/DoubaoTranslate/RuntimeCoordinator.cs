using System;
using System.Windows;
using System.Windows.Threading;
using DoubaoTranslateCore;

namespace DoubaoTranslate;

/// <summary>
/// 运行时的总调度（对应 Mac 版的 RuntimeCoordinator + AppDelegate）：
/// 创建窗口、管理引导 / 登录页、注册全局快捷键、启停划词监听。
/// 所有成员在 UI 线程调用。
/// </summary>
public sealed class RuntimeCoordinator
{
    public static RuntimeCoordinator Shared { get; } = new();

    /// <summary>一次性迁移标记：旧版本默认固定划词结果面板，新版本默认不固定。</summary>
    private const string PinSelectionPanelDefaultMigrationKey = "pinSelectionPanelDefaultOffV1";

    private readonly AppModel model = AppModel.Shared;

    private readonly Lazy<SelectionPanels> panels;

    private SelectionCoordinator? selection;

    private GlobalHotKeyManager? hotKeyManager;

    private TrayIconController? tray;

    private UiThreadWatchdog? watchdog;

    private MainWindow? mainWindow;

    private SettingsWindow? settingsWindow;

    private OnboardingWindow? onboardingWindow;

    private LoginWindow? loginWindow;

    private bool didStart;

    private RuntimeCoordinator()
    {
        panels = new Lazy<SelectionPanels>(() => new SelectionPanels());
    }

    /// <summary>正在退出：此时关闭窗口不再只是隐藏。</summary>
    public bool IsShuttingDown { get; private set; }

    public void Start()
    {
        if (didStart)
        {
            return;
        }
        didStart = true;

        // 划词结果面板默认不再固定；旧版本写下的 true 只重置一次。
        MigrateSelectionPanelPinDefault();

        // 主窗口常驻（关闭只是隐藏）。登录用的 WebView2 只在打开登录页时创建。
        EnsureMainWindow();

        selection = new SelectionCoordinator(panels.Value);
        selection.Start(model);

        ReloadGlobalShortcut();

        model.PropertyChanged += OnModelPropertyChanged;
        tray = TrayIconController.Create(this);

        // 鼠标卡顿的排障证据：UI 线程长时间没回到消息循环时写日志。
        watchdog = new UiThreadWatchdog();

        model.Bootstrap();

        // 与 Mac 版一致：启动片刻后再激活并打开主窗口。
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            OpenMainWindow();
        };
        timer.Start();
    }

    public void ReloadGlobalShortcut()
    {
        hotKeyManager ??= CreateHotKeyManager();
        hotKeyManager.Register(model.ShortcutOption);
    }

    private GlobalHotKeyManager CreateHotKeyManager()
    {
        var manager = new GlobalHotKeyManager();
        manager.Pressed += TranslateCurrentSelection;
        return manager;
    }

    /// <summary>窗口重新激活后重新注册快捷键，避免系统休眠、会话切换后注册失效。</summary>
    public void RecoverAfterActivation()
    {
        if (!didStart)
        {
            return;
        }
        ReloadGlobalShortcut();
    }

    public void TranslateCurrentSelection() => selection?.TranslateCurrentSelection();

    public void TranslateClipboard() => selection?.TranslateClipboard();

    public void HideSelectionPanels() => selection?.HidePanels();

    public void OpenMainWindow()
    {
        if (IsShuttingDown)
        {
            return;
        }

        EnsureMainWindow();
        var window = mainWindow!;
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }
        if (!window.IsVisible)
        {
            window.Show();
        }
        window.Activate();
    }

    public void OpenSettings()
    {
        EnsureMainWindow();
        if (settingsWindow is null)
        {
            settingsWindow = new SettingsWindow { Owner = mainWindow };
            settingsWindow.Closed += (_, _) => settingsWindow = null;
        }
        if (!settingsWindow.IsVisible)
        {
            settingsWindow.Show();
        }
        settingsWindow.Activate();
    }

    /// <summary>托盘里的“登录豆包… / 豆包账号”：打开主窗口后稍候再弹登录页（对应 Mac 版菜单）。</summary>
    public void ShowAccount()
    {
        OpenMainWindow();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(model.ShowLogin));
    }

    public void Exit()
    {
        if (IsShuttingDown)
        {
            return;
        }
        IsShuttingDown = true;

        DisposeRuntime();
        Application.Current.Shutdown();
    }

    /// <summary>释放托盘图标、鼠标钩子、看门狗与快捷键注册。</summary>
    public void DisposeRuntime()
    {
        watchdog?.Dispose();
        watchdog = null;
        selection?.Dispose();
        tray?.Dispose();
        hotKeyManager?.Dispose();
        model.Api.CookieStore.Dispose();
    }

    private void EnsureMainWindow()
    {
        if (mainWindow is null)
        {
            mainWindow = new MainWindow();
            Application.Current.MainWindow = mainWindow;
            // 提前创建句柄，避免首次显示时按错误的显示器 DPI 定位。
            new System.Windows.Interop.WindowInteropHelper(mainWindow).EnsureHandle();
        }
    }

    private void MigrateSelectionPanelPinDefault()
    {
        var store = model.Settings.Store;
        if (store.GetBool(PinSelectionPanelDefaultMigrationKey) == true)
        {
            return;
        }
        store.SetBool(PreferenceKeys.PinSelectionPanelOnTop, false);
        store.SetBool(PinSelectionPanelDefaultMigrationKey, true);
    }

    private void OnModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.ActiveSheet))
        {
            ApplyActiveSheet();
        }
    }

    /// <summary>引导 / 登录页同一时间只显示一个，由 AppModel.ActiveSheet 决定（对应 Mac 版的 sheet）。</summary>
    private void ApplyActiveSheet()
    {
        if (IsShuttingDown)
        {
            return;
        }

        switch (model.ActiveSheet)
        {
            case AppSheet.None:
                HideLogin();
                onboardingWindow?.Hide();
                break;
            case AppSheet.Onboarding:
                HideLogin();
                ShowOnboarding();
                break;
            case AppSheet.Login:
                onboardingWindow?.Hide();
                ShowLogin();
                break;
        }
    }

    private void ShowOnboarding()
    {
        EnsureMainWindow();
        if (onboardingWindow is null)
        {
            onboardingWindow = new OnboardingWindow { Owner = mainWindow };
        }
        if (!onboardingWindow.IsVisible)
        {
            onboardingWindow.Show();
        }
        onboardingWindow.Activate();
    }

    private void ShowLogin()
    {
        EnsureMainWindow();
        if (loginWindow is null)
        {
            loginWindow = new LoginWindow { Owner = mainWindow };
        }
        if (!loginWindow.IsVisible)
        {
            loginWindow.Show();
            loginWindow.BeginLogin();
        }
        loginWindow.Activate();
    }

    private void HideLogin()
    {
        if (loginWindow is null)
        {
            return;
        }
        loginWindow.EndLogin();
        loginWindow.Hide();
    }
}
