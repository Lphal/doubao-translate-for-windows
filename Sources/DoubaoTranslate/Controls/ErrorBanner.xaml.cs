using System;
using System.Windows;
using System.Windows.Controls;

namespace DoubaoTranslate.Controls;

public partial class ErrorBanner : UserControl
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message),
        typeof(string),
        typeof(ErrorBanner),
        new FrameworkPropertyMetadata(string.Empty, OnMessageChanged));

    public static readonly DependencyProperty ShowRetryProperty = DependencyProperty.Register(
        nameof(ShowRetry),
        typeof(bool),
        typeof(ErrorBanner),
        new FrameworkPropertyMetadata(false, OnShowRetryChanged));

    public ErrorBanner()
    {
        InitializeComponent();
    }

    public event EventHandler? Retry;

    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public bool ShowRetry
    {
        get => (bool)GetValue(ShowRetryProperty);
        set => SetValue(ShowRetryProperty, value);
    }

    private static void OnMessageChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        ((ErrorBanner)dependencyObject).messageLabel.Text = e.NewValue as string ?? string.Empty;
    }

    private static void OnShowRetryChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        ((ErrorBanner)dependencyObject).retryButton.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnRetryClicked(object sender, RoutedEventArgs e) => Retry?.Invoke(this, EventArgs.Empty);
}
