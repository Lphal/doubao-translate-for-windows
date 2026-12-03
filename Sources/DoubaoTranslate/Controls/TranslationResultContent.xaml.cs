using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace DoubaoTranslate.Controls;

/// <summary>译文展示区：加载 / 成功 / 出错 / 空四种状态，对应 Mac 版的 TranslationResultContent。</summary>
public partial class TranslationResultContent : UserControl
{
    public static readonly DependencyProperty OriginProperty = DependencyProperty.Register(
        nameof(Origin),
        typeof(TranslationOrigin),
        typeof(TranslationResultContent),
        new FrameworkPropertyMetadata(TranslationOrigin.Input, OnStatePropertyChanged));

    /// <summary>译文最大可见高度；超过后出现滚动条。NaN（默认值）表示不限制，铺满外框。</summary>
    public static readonly DependencyProperty ResultTextMaxVisibleHeightProperty = DependencyProperty.Register(
        nameof(ResultTextMaxVisibleHeight),
        typeof(double),
        typeof(TranslationResultContent),
        new FrameworkPropertyMetadata(double.NaN, OnMaxVisibleHeightChanged));

    private readonly AppModel model = AppModel.Shared;

    public TranslationResultContent()
    {
        InitializeComponent();
        resultText.MaxVisibleHeight = ResultTextMaxVisibleHeight;
        errorBanner.Retry += (_, _) => model.Retranslate(Origin);
        model.PropertyChanged += OnModelPropertyChanged;
        UpdateState();
    }

    public event EventHandler? LoginRequested;

    public TranslationOrigin Origin
    {
        get => (TranslationOrigin)GetValue(OriginProperty);
        set => SetValue(OriginProperty, value);
    }

    public double ResultTextMaxVisibleHeight
    {
        get => (double)GetValue(ResultTextMaxVisibleHeightProperty);
        set => SetValue(ResultTextMaxVisibleHeightProperty, value);
    }

    private static void OnStatePropertyChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        ((TranslationResultContent)dependencyObject).UpdateState();
    }

    private static void OnMaxVisibleHeightChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        ((TranslationResultContent)dependencyObject).resultText.MaxVisibleHeight = (double)e.NewValue;
    }

    private bool IsRelevant(string? propertyName) => Origin == TranslationOrigin.Input
        ? propertyName is nameof(AppModel.InputResult) or nameof(AppModel.InputErrorMessage) or nameof(AppModel.IsTranslatingInput)
        : propertyName is nameof(AppModel.SelectionResult) or nameof(AppModel.SelectionErrorMessage) or nameof(AppModel.IsTranslatingSelection);

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (IsRelevant(e.PropertyName) || e.PropertyName is nameof(AppModel.IsSignedIn))
        {
            UpdateState();
        }
    }

    private void UpdateState()
    {
        var isTranslating = model.IsTranslating(Origin);
        var result = isTranslating ? null : model.Result(Origin);
        var error = isTranslating || result is not null ? null : model.ErrorMessage(Origin);

        loadingState.Visibility = isTranslating ? Visibility.Visible : Visibility.Collapsed;
        // 显式停止旋转动画：划词结果窗是透明分层窗口，动画不停止会让整窗持续重绘、长期占用 GPU。
        spinner.SetActive(isTranslating);
        successState.Visibility = result is not null ? Visibility.Visible : Visibility.Collapsed;
        errorState.Visibility = error is not null ? Visibility.Visible : Visibility.Collapsed;
        emptyState.Visibility = isTranslating || result is not null || error is not null
            ? Visibility.Collapsed
            : Visibility.Visible;

        if (result is not null)
        {
            resultText.IsMarkdown = result.IsFormatted;
            resultText.Text = result.TranslatedText;
            var detected = model.DetectedSourceDisplayName(Origin);
            detectedLabel.Text = detected is null ? string.Empty : $"检测到 {detected}";
            detectedLabel.Visibility = detected is null ? Visibility.Collapsed : Visibility.Visible;
        }

        if (error is not null)
        {
            errorBanner.Message = error;
            errorBanner.ShowRetry = model.IsSignedIn;
            loginButton.Visibility = model.IsSignedIn ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private async void OnCopyClicked(object sender, RoutedEventArgs e)
    {
        model.CopyResult(Origin);
        copyIcon.Text = Icons.CheckMark;
        await Task.Delay(TimeSpan.FromMilliseconds(1200));
        copyIcon.Text = Icons.Copy;
    }

    private void OnSpeakClicked(object sender, RoutedEventArgs e) => model.SpeakResult(Origin);

    private void OnRetranslateClicked(object sender, RoutedEventArgs e) => model.Retranslate(Origin);

    private void OnLoginClicked(object sender, RoutedEventArgs e)
    {
        LoginRequested?.Invoke(this, EventArgs.Empty);
    }
}
