using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DoubaoTranslate.Controls;
using DoubaoTranslate.Native;
using DoubaoTranslateCore;

namespace DoubaoTranslate;

/// <summary>主窗口：输入翻译，对应 Mac 版的 MainWindowView。</summary>
public partial class MainWindow : Window
{
    private readonly AppModel model = AppModel.Shared;

    private bool pinOnTop;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = model;
        pinOnTop = model.Settings.Store.GetBool(PreferenceKeys.PinMainWindowOnTop) ?? false;
        UpdatePinState();
        UpdateBanner();
        UpdateInputState();
        model.PropertyChanged += OnModelPropertyChanged;
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppModel.SourceText):
                UpdateInputState();
                break;
            case nameof(AppModel.IsSignedIn):
                UpdateBanner();
                break;
        }
    }

    private void UpdateBanner()
    {
        loginBanner.Visibility = model.IsSignedIn ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateInputState()
    {
        var count = TextMetrics.Count(model.SourceText);
        var overLimit = count > TranslationRequest.MaximumTextLength;
        counterLabel.Text = $"{count}/{TranslationRequest.MaximumTextLength}";
        counterLabel.Foreground = (Brush)FindResource(overLimit ? "DangerBrush" : "TextSecondaryBrush");
        clearButton.IsEnabled = model.SourceText.Length > 0;
        translateButton.IsEnabled = model.SourceText.Trim().Length > 0;
    }

    private void UpdatePinState()
    {
        Topmost = pinOnTop;
        pinIcon.Text = pinOnTop ? Icons.Pinned : Icons.Pin;
        pinButton.ToolTip = pinOnTop ? "取消置顶" : "置顶窗口";
        pinButton.Foreground = (Brush)FindResource(pinOnTop ? "AccentBrush" : "TextSecondaryBrush");
    }

    private bool didCenterWindow;

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        // 首次显示时按主显示器工作区居中：CenterScreen 在带自定义 DPI 清单、
        // 且窗口句柄被提前创建（承载隐藏 WebView2）时可能算错位置。
        if (!didCenterWindow)
        {
            didCenterWindow = true;
            CenterOnPrimaryWorkArea();
        }
        WindowSupport.ClampToWorkArea(this);
        editor.FocusEditor();
        model.PresentInitialFlowIfNeeded();
    }

    private void CenterOnPrimaryWorkArea()
    {
        // GetDpiForMonitor 对 PerMonitorV2 进程固定返回 96，必须用 GetDpiForWindow；
        // 而 WPF 会把 Left/Top 乘上窗口所在显示器的缩放，所以这里同一比例换算。
        var scale = MonitorGeometry.DpiScaleForWindow(WindowSupport.GetHandle(this));
        if (scale <= 0)
        {
            return;
        }
        var work = MonitorGeometry.Primary().WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;
        var leftPhysical = work.Left + (work.Width - width * scale) / 2;
        var topPhysical = work.Top + (work.Height - height * scale) / 2;
        Left = leftPhysical / scale;
        Top = topPhysical / scale;
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        // 对应 Mac 版的 applicationDidBecomeActive：系统休眠、会话切换后重新注册快捷键。
        RuntimeCoordinator.Shared.RecoverAfterActivation();
    }

    /// <summary>关闭主窗口只是收进托盘；只有托盘菜单里的“退出”才真正退出。</summary>
    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!RuntimeCoordinator.Shared.IsShuttingDown)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void OnClearClicked(object sender, RoutedEventArgs e)
    {
        model.SourceText = string.Empty;
        editor.FocusEditor();
    }

    private void OnTranslateClicked(object sender, RoutedEventArgs e) => model.TranslateInput();

    private void OnTranslateRequested(object? sender, EventArgs e) => model.TranslateInput();

    private void OnPinClicked(object sender, RoutedEventArgs e)
    {
        pinOnTop = !pinOnTop;
        model.Settings.Store.SetBool(PreferenceKeys.PinMainWindowOnTop, pinOnTop);
        UpdatePinState();
    }

    private void OnSettingsClicked(object sender, RoutedEventArgs e) => RuntimeCoordinator.Shared.OpenSettings();

    private void OnLoginRequested(object sender, EventArgs e) => model.ShowLogin();
}
