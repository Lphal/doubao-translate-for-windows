using System;
using System.Windows;
using System.Windows.Input;

namespace DoubaoTranslate.Views;

/// <summary>
/// 不抢焦点的划词气泡窗口（对应 Mac 版的 nonactivating NSPanel）。
/// 点击后交给 SelectionCoordinator 发起翻译。
/// </summary>
public partial class SelectionBubbleWindow : Window
{
    public SelectionBubbleWindow()
    {
        InitializeComponent();
        WindowSupport.MakeNonActivating(this);
    }

    public event EventHandler? Clicked;

    private void OnSurfaceClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Clicked?.Invoke(this, EventArgs.Empty);
    }
}
