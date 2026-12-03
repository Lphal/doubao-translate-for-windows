using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using DoubaoTranslateCore;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace DoubaoTranslate;

/// <summary>
/// 应用内豆包登录（对应 Mac 版的 LoginView）。登录态保存在加密的 Cookie 缓存里，
/// WebView2 只在打开登录页时创建、登录页关闭就销毁，避免常驻后台占用资源。
/// 登录页里的 Cookie 会同步进缓存，成功后自动关闭。
/// </summary>
public partial class LoginWindow : Window
{
    private const string LoadFailureMessage = "登录页加载失败，请检查网络后重试";

    private const string InitFailureMessage = "登录组件初始化失败，请重试。";

    private const string ProcessFailureMessage = "登录组件已断开，请点击“重新加载”重试。";

    private readonly AppModel model = AppModel.Shared;

    private DispatcherTimer? pollTimer;

    private WebView2? webView;

    private CoreWebView2? core;

    private bool initializing;

    /// <summary>每次显示 / 隐藏登录页都会递增，用来丢弃已经过期的异步初始化。</summary>
    private int session;

    public LoginWindow()
    {
        InitializeComponent();
    }

    /// <summary>每次显示时重新加载登录页并开始轮询登录态（对应 Mac 版 sheet 的 .task）。</summary>
    public async void BeginLogin()
    {
        if (initializing)
        {
            return;
        }

        ShowError(null);
        var generation = ++session;
        initializing = true;
        try
        {
            if (!await EnsureWebViewAsync(generation))
            {
                return;
            }
            if (generation != session)
            {
                return;
            }
            try
            {
                core!.Navigate(TranslationAPI.LoginURL.ToString());
            }
            catch (Exception error) when (error is InvalidOperationException or COMException)
            {
                AppLog.Error("打开登录页失败", error);
                ShowError(InitFailureMessage);
                ResetWebView();
                return;
            }
            StartPolling();
        }
        finally
        {
            if (generation == session)
            {
                initializing = false;
            }
        }
    }

    /// <summary>登录页隐藏时调用：停掉轮询并销毁 WebView2，浏览器进程随之退出。</summary>
    public void EndLogin()
    {
        session++;
        initializing = false;
        StopPolling();
        ResetWebView();
    }

    private async Task<bool> EnsureWebViewAsync(int generation)
    {
        try
        {
            if (webView is null)
            {
                webView = new WebView2();
                webViewHost.Children.Insert(0, webView);
            }

            var environment = await model.Api.CookieStore.EnsureEnvironmentAsync();
            if (generation != session)
            {
                return false;
            }

            await webView.EnsureCoreWebView2Async(environment);
            if (generation != session)
            {
                return false;
            }

            var current = webView.CoreWebView2 ?? throw new InvalidOperationException("WebView2 初始化未完成");
            if (!ReferenceEquals(current, core))
            {
                if (core is not null)
                {
                    Unsubscribe(core);
                }
                core = current;
                core.NavigationCompleted += OnNavigationCompleted;
                core.ProcessFailed += OnProcessFailed;
                model.Api.UserAgent = core.Settings.UserAgent;
                await model.Api.CookieStore.AttachAsync(core.CookieManager);
            }
            return true;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            StopPolling();
            ResetWebView();
            ShowError("未检测到 Microsoft Edge WebView2 运行时，请先安装后重试。");
            return false;
        }
        catch (Exception error)
        {
            AppLog.Error("初始化登录组件失败", error);
            StopPolling();
            ResetWebView();
            ShowError(InitFailureMessage);
            return false;
        }
    }

    private void StartPolling()
    {
        StopPolling();
        pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        pollTimer.Tick += (_, _) => _ = PollAsync();
        pollTimer.Start();
    }

    private void StopPolling()
    {
        pollTimer?.Stop();
        pollTimer = null;
    }

    private async Task PollAsync()
    {
        try
        {
            var state = await model.Api.AuthStatusAsync();
            if (state.Kind == AuthStatusKind.SignedIn)
            {
                // 先趁 WebView2 还活着把 Cookie 落盘，再关闭登录页。
                await model.Api.CookieStore.PersistAllCookiesAsync();
                StopPolling();
                model.HandleLoginSucceeded(state.DisplayName);
            }
        }
        catch (Exception)
        {
            // 网络异常时继续轮询。
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        // 被新导航取代的请求会以 OperationCanceled 结束，不算加载失败。
        if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
        {
            ShowError(LoadFailureMessage);
        }
        else if (e.IsSuccess)
        {
            ShowError(null);
        }
    }

    /// <summary>
    /// WebView2 进程被结束（例如用户在任务管理器里杀掉 msedgewebview2）时，
    /// 当前控制器就永久失效了，必须销毁并允许下次重新创建；否则“重新加载”也救不回来。
    /// </summary>
    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        AppLog.Error(
            $"登录组件进程异常退出（{e.ProcessFailedKind}）",
            new InvalidOperationException(e.ProcessFailedKind.ToString()));
        StopPolling();
        ShowError(ProcessFailureMessage);
        var generation = session;
        // 不能在 WebView2 自己的事件回调里销毁控件，排到下一次消息循环。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (generation == session)
            {
                ResetWebView();
            }
        }));
    }

    private void ShowError(string? message)
    {
        errorOverlay.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        errorLabel.Text = message ?? string.Empty;
    }

    private void OnReloadClicked(object sender, RoutedEventArgs e)
    {
        ShowError(null);
        if (core is null || webView is null)
        {
            BeginLogin();
            return;
        }

        try
        {
            core.Reload();
            StartPolling();
        }
        catch (Exception error) when (error is InvalidOperationException or COMException)
        {
            // 控制器已失效：销毁后重新初始化，而不是停在一个永远失败的状态。
            AppLog.Error("重新加载登录页失败", error);
            ResetWebView();
            BeginLogin();
        }
    }

    private void ResetWebView()
    {
        if (core is not null)
        {
            Unsubscribe(core);
            core = null;
        }

        model.Api.CookieStore.Release();

        if (webView is null)
        {
            return;
        }

        webViewHost.Children.Remove(webView);
        try
        {
            webView.Dispose();
        }
        catch (Exception error) when (error is InvalidOperationException or COMException)
        {
            AppLog.Error("释放登录组件失败", error);
        }
        webView = null;
    }

    private void Unsubscribe(CoreWebView2 target)
    {
        target.NavigationCompleted -= OnNavigationCompleted;
        target.ProcessFailed -= OnProcessFailed;
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        // 引导过程中关闭登录页则回到引导；否则直接收起。
        model.ActiveSheet = model.Settings.OnboardingCompleted ? AppSheet.None : AppSheet.Onboarding;
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e) => WindowSupport.ClampToWorkArea(this);

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!RuntimeCoordinator.Shared.IsShuttingDown)
        {
            e.Cancel = true;
            model.ActiveSheet = AppSheet.None;
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e) => ResetWebView();
}
