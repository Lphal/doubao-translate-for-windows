using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using DoubaoTranslateCore;

namespace DoubaoTranslate.Views;

/// <summary>划词翻译结果浮窗，对应 Mac 版的 SelectionResultPanelView。</summary>
public partial class SelectionResultWindow : Window
{
    private readonly AppModel model = AppModel.Shared;

    private bool pinned;

    public SelectionResultWindow()
    {
        InitializeComponent();
        DataContext = model;
        WindowSupport.MakeNonActivating(this);

        // 默认不固定：点击面板外部就会关闭（对应 Mac 版默认固定，Windows 版按使用习惯改成不固定）。
        pinned = model.Settings.Store.GetBool(PreferenceKeys.PinSelectionPanelOnTop) ?? false;
        UpdatePinState();

        model.PropertyChanged += OnModelPropertyChanged;
        sourceText.Text = model.CurrentDisplayedSourceText;
    }

    /// <summary>用户点了关闭（或按了 Esc）。</summary>
    public event EventHandler? CloseRequested;

    /// <summary>窗口尺寸变化（结果返回、内容撑高）后需要重新收敛到屏幕内。</summary>
    public event EventHandler? LayoutChanged;

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.CurrentDisplayedSourceText))
        {
            sourceText.Text = model.CurrentDisplayedSourceText;
            sourceText.ScrollToHome();
        }
    }

    private void UpdatePinState()
    {
        pinIcon.Text = pinned ? Icons.Pinned : Icons.Pin;
        pinButton.ToolTip = pinned ? "取消固定（点击外部将关闭面板）" : "固定面板（只能手动关闭）";
        pinButton.Foreground = (Brush)FindResource(pinned ? "AccentBrush" : "TextSecondaryBrush");
    }

    /// <summary>面板是否被用户固定（固定后只能手动关闭，对应 Mac 版的 pinSelectionPanelOnTop）。</summary>
    public bool IsPinned => pinned;

    private void OnPinClicked(object sender, RoutedEventArgs e)
    {
        pinned = !pinned;
        model.Settings.Store.SetBool(PreferenceKeys.PinSelectionPanelOnTop, pinned);
        UpdatePinState();
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void OnLoginRequested(object sender, EventArgs e) => model.ShowLogin();

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e) => LayoutChanged?.Invoke(this, EventArgs.Empty);

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
