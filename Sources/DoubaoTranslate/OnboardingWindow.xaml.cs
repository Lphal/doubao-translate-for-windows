using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using DoubaoTranslateCore;

namespace DoubaoTranslate;

/// <summary>首次使用的引导页，对应 Mac 版的 OnboardingView。</summary>
public partial class OnboardingWindow : Window
{
    private readonly AppModel model = AppModel.Shared;

    public OnboardingWindow()
    {
        InitializeComponent();
        model.PropertyChanged += OnModelPropertyChanged;
        UpdateStep();
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.IsSignedIn))
        {
            UpdateStep();
        }
    }

    private void UpdateStep()
    {
        var complete = model.IsSignedIn;
        stepBadge.Background = (Brush)FindResource(complete ? "SuccessSoftBrush" : "AccentFaintBrush");
        stepBadgeContent.Foreground = (Brush)FindResource(complete ? "SuccessBrush" : "AccentBrush");
        stepBadgeContent.FontFamily = complete ? Icons.IconFontFamily : SystemFonts.MessageFontFamily;
        stepBadgeContent.Text = complete ? Icons.CheckMark : "1";
        stepButton.Content = complete ? "已登录" : "登录";
        stepButton.IsEnabled = !complete;
        startButton.IsEnabled = complete;
    }

    private void OnStepClicked(object sender, RoutedEventArgs e) => model.ShowLogin();

    private void OnLaterClicked(object sender, RoutedEventArgs e) => model.DismissSheet();

    private void OnStartClicked(object sender, RoutedEventArgs e) => model.CompleteOnboarding();

    private void OnWindowLoaded(object sender, RoutedEventArgs e) => WindowSupport.ClampToWorkArea(this);

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!RuntimeCoordinator.Shared.IsShuttingDown)
        {
            e.Cancel = true;
            model.DismissSheet();
        }
    }
}
