using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using DoubaoTranslateCore;

namespace DoubaoTranslate;

/// <summary>当前展示的引导 / 登录页，对应 Mac 版的 AppSheet。</summary>
public enum AppSheet
{
    None,
    Onboarding,
    Login,
}

public enum TranslationOrigin
{
    Input,
    Selection,
}

/// <summary>应用状态与翻译流程（对应 Mac 版 AppModel.swift）。所有成员在 UI 线程调用。</summary>
public sealed class AppModel : ObservableObject
{
    private sealed class TranslationOutputState
    {
        public TranslationResult? Result;

        public string? ErrorMessage;

        public bool IsTranslating;

        public TranslationRequest? Request;
    }

    /// <summary>URLSession 的流式响应偶尔会保持连接但不结束；给整个翻译流程再加一道硬超时。</summary>
    private static readonly TimeSpan TranslationTimeout = TimeSpan.FromSeconds(35);

    public static readonly AppModel Shared = new(TranslationAPI.Shared, AppSettings.Default);

    private readonly TranslationLanguageClient languageClient = new();

    private readonly SpeechService speechSynthesizer = new();

    private string sourceText = string.Empty;
    private string? sourceLanguageCode;
    private string targetLanguageCode;
    private TranslationService service;
    private IReadOnlyList<Language> languages = LanguageCatalog.FallbackLanguages;
    private AuthState authState = AuthState.Checking;
    private TranslationOutputState inputOutput = new();
    private TranslationOutputState selectionOutput = new();
    private string? inputFormattedText;
    private int selectionResultMaxLines;
    private int mainInputMaxLines;
    private int mainOutputMaxLines;
    private GlobalShortcutOption shortcutOption;
    private bool selectionTranslationEnabled;
    private RichTextMode richTextMode;
    private IReadOnlyList<BlacklistedApp> selectionBlacklist = [];
    private AppSheet activeSheet;

    private CancellationTokenSource? translationCts;
    private CancellationTokenSource? autoTranslateCts;
    private Task? bootstrapTask;
    private bool didBootstrap;
    private TranslationRequest? lastRequest;
    private TranslationOrigin lastOrigin = TranslationOrigin.Input;

    public AppModel(TranslationAPI api, AppSettings settings)
    {
        Api = api;
        Settings = settings;
        service = settings.Service;
        targetLanguageCode = settings.TargetLanguageCode ?? "en";
        selectionResultMaxLines = settings.SelectionResultMaxLines;
        mainInputMaxLines = settings.MainInputMaxLines;
        mainOutputMaxLines = settings.MainOutputMaxLines;
        shortcutOption = settings.Shortcut;
        selectionTranslationEnabled = settings.SelectionTranslationEnabled;
        richTextMode = settings.RichTextMode;
        selectionBlacklist = settings.SelectionBlacklist;
    }

    public TranslationAPI Api { get; }

    public AppSettings Settings { get; }

    public SpeechService Speech => speechSynthesizer;

    public string SourceText
    {
        get => sourceText;
        set
        {
            if (!SetProperty(ref sourceText, value))
            {
                return;
            }
            UpdateOutputState(TranslationOrigin.Input, state =>
            {
                state.Result = null;
                state.ErrorMessage = null;
            });
            InputFormattedText = null;
            ScheduleAutoTranslate();
        }
    }

    public string? SourceLanguageCode
    {
        get => sourceLanguageCode;
        private set => SetProperty(ref sourceLanguageCode, value);
    }

    public string TargetLanguageCode
    {
        get => targetLanguageCode;
        private set
        {
            if (SetProperty(ref targetLanguageCode, value))
            {
                OnPropertyChanged(nameof(TargetDisplayName));
            }
        }
    }

    public TranslationService Service
    {
        get => service;
        private set
        {
            if (SetProperty(ref service, value))
            {
                OnPropertyChanged(nameof(ServiceDisplayName));
            }
        }
    }

    public string ServiceDisplayName => service.DisplayName();

    public IReadOnlyList<Language> Languages
    {
        get => languages;
        private set
        {
            if (SetProperty(ref languages, value))
            {
                OnPropertyChanged(nameof(SourceDisplayName));
                OnPropertyChanged(nameof(TargetDisplayName));
            }
        }
    }

    public AuthState AuthState
    {
        get => authState;
        private set
        {
            if (SetProperty(ref authState, value))
            {
                OnPropertyChanged(nameof(IsSignedIn));
                OnPropertyChanged(nameof(AccountStatusLabel));
                OnPropertyChanged(nameof(HasCompletedOnboarding));
            }
        }
    }

    public bool IsSignedIn => authState.IsSignedIn;

    public string? InputFormattedText
    {
        get => inputFormattedText;
        set => SetProperty(ref inputFormattedText, value);
    }

    public int SelectionResultMaxLines
    {
        get => selectionResultMaxLines;
        private set
        {
            if (SetProperty(ref selectionResultMaxLines, value))
            {
                OnPropertyChanged(nameof(SelectionResultMaxVisibleHeight));
            }
        }
    }

    public double SelectionResultMaxVisibleHeight => TranslationTextLayout.ResultMaxVisibleHeight(selectionResultMaxLines);

    public int MainInputMaxLines
    {
        get => mainInputMaxLines;
        private set
        {
            if (SetProperty(ref mainInputMaxLines, value))
            {
                OnPropertyChanged(nameof(InputMaxVisibleHeight));
            }
        }
    }

    public double InputMaxVisibleHeight => TranslationTextLayout.InputMaxVisibleHeight(mainInputMaxLines);

    public int MainOutputMaxLines
    {
        get => mainOutputMaxLines;
        private set
        {
            if (SetProperty(ref mainOutputMaxLines, value))
            {
                OnPropertyChanged(nameof(OutputMaxVisibleHeight));
            }
        }
    }

    public double OutputMaxVisibleHeight => TranslationTextLayout.ResultMaxVisibleHeight(mainOutputMaxLines);

    public GlobalShortcutOption ShortcutOption
    {
        get => shortcutOption;
        private set => SetProperty(ref shortcutOption, value);
    }

    public bool SelectionTranslationEnabled
    {
        get => selectionTranslationEnabled;
        private set => SetProperty(ref selectionTranslationEnabled, value);
    }

    public IReadOnlyList<BlacklistedApp> SelectionBlacklist
    {
        get => selectionBlacklist;
        private set => SetProperty(ref selectionBlacklist, value);
    }

    public AppSheet ActiveSheet
    {
        get => activeSheet;
        set => SetProperty(ref activeSheet, value);
    }

    // ---- 供界面绑定的输出状态 ----

    public TranslationResult? InputResult => inputOutput.Result;

    public TranslationResult? SelectionResult => selectionOutput.Result;

    public string? InputErrorMessage => inputOutput.ErrorMessage;

    public string? SelectionErrorMessage => selectionOutput.ErrorMessage;

    public bool IsTranslatingInput => inputOutput.IsTranslating;

    public bool IsTranslatingSelection => selectionOutput.IsTranslating;

    /// <summary>划词浮窗里显示的原文。</summary>
    public string CurrentDisplayedSourceText => selectionOutput.Request?.Text ?? string.Empty;

    public string SourceDisplayName
    {
        get
        {
            if (SourceLanguageCode is null)
            {
                return "自动检测";
            }
            return LanguageFor(SourceLanguageCode)?.Name ?? SourceLanguageCode;
        }
    }

    public string TargetDisplayName => LanguageFor(TargetLanguageCode)?.Name ?? TargetLanguageCode;

    public string? DetectedSourceDisplayName(TranslationOrigin origin)
    {
        if (Result(origin)?.DetectedSourceLanguageCode is not string code)
        {
            return null;
        }
        return LanguageFor(code)?.Name ?? code;
    }

    public TranslationResult? Result(TranslationOrigin origin) => OutputState(origin).Result;

    public string? ErrorMessage(TranslationOrigin origin) => OutputState(origin).ErrorMessage;

    public bool IsTranslating(TranslationOrigin origin) => OutputState(origin).IsTranslating;

    public bool HasCompletedOnboarding => Settings.OnboardingCompleted && authState.IsSignedIn;

    public string AccountStatusLabel
    {
        get
        {
            switch (authState.Kind)
            {
                case AuthStatusKind.Checking:
                    return Api.HasAttemptedAuthentication ? "未登录" : "检查中";
                case AuthStatusKind.SignedOut:
                    return "未登录";
                case AuthStatusKind.SignedIn:
                    return authState.DisplayName is { Length: > 0 } name ? name : "已登录";
                case AuthStatusKind.Expired:
                    return "登录已过期";
                default:
                    return string.Empty;
            }
        }
    }

    public void Bootstrap()
    {
        if (didBootstrap)
        {
            return;
        }
        didBootstrap = true;
        bootstrapTask = BootstrapAsync();
    }

    private async Task BootstrapAsync()
    {
        try
        {
            await LoadLanguagesAsync();
            var resolvedState = await RefreshAuthAsync();
            if (!Settings.OnboardingCompleted)
            {
                ActiveSheet = AppSheet.Onboarding;
            }
            else if (resolvedState is { Kind: AuthStatusKind.SignedOut })
            {
                // 只有服务端明确返回未登录时才自动弹登录框；
                // 网络异常等无法确认的情况不弹窗，避免误弹后又自动关闭。
                ActiveSheet = AppSheet.Login;
            }
        }
        catch (Exception)
        {
            // 启动检查无论成败都必须结束，否则等待它的翻译会一直停在“正在翻译”。
            if (AuthState.Kind == AuthStatusKind.Checking)
            {
                AuthState = AuthState.SignedOut;
            }
        }
    }

    /// <summary>等待启动时的登录检查结束（含语言列表加载）。</summary>
    public Task WaitForBootstrapAsync() => bootstrapTask ?? Task.CompletedTask;

    public void PresentInitialFlowIfNeeded()
    {
        if (Settings.OnboardingCompleted)
        {
            return;
        }
        ActiveSheet = AppSheet.Onboarding;
    }

    public void CompleteOnboarding()
    {
        Settings.OnboardingCompleted = true;
        ActiveSheet = AppSheet.None;
    }

    public void ShowLogin()
    {
        RuntimeCoordinator.Shared.OpenMainWindow();
        ActiveSheet = AppSheet.Login;
    }

    public void DismissSheet() => ActiveSheet = AppSheet.None;

    public void HandleLoginSucceeded(string? displayName)
    {
        AuthState = AuthState.SignedIn(displayName);
        foreach (var origin in new[] { TranslationOrigin.Input, TranslationOrigin.Selection })
        {
            UpdateOutputState(origin, state => state.ErrorMessage = null);
        }
        Settings.OnboardingCompleted = true;
        ActiveSheet = AppSheet.None;
    }

    public void MarkAuthenticationExpired() => AuthState = AuthState.Expired;

    public void SelectSourceLanguage(string? code)
    {
        if (SourceLanguageCode == code)
        {
            return;
        }
        SourceLanguageCode = code;
        OnPropertyChanged(nameof(SourceDisplayName));
        AutoTranslateAfterConfigurationChange();
    }

    public void SelectTargetLanguage(string code)
    {
        if (TargetLanguageCode == code)
        {
            return;
        }
        TargetLanguageCode = code;
        Settings.TargetLanguageCode = code;
        AutoTranslateAfterConfigurationChange();
    }

    public void SelectService(TranslationService value)
    {
        if (Service == value)
        {
            return;
        }
        Service = value;
        Settings.Service = value;
        AutoTranslateAfterConfigurationChange();
    }

    public void UpdateShortcut(GlobalShortcutOption shortcut)
    {
        ShortcutOption = shortcut;
        Settings.Shortcut = shortcut;
        RuntimeCoordinator.Shared.ReloadGlobalShortcut();
    }

    public void SetSelectionTranslationEnabled(bool enabled)
    {
        if (SelectionTranslationEnabled == enabled)
        {
            return;
        }
        SelectionTranslationEnabled = enabled;
        Settings.SelectionTranslationEnabled = enabled;
        if (!enabled)
        {
            RuntimeCoordinator.Shared.HideSelectionPanels();
        }
    }

    public RichTextMode RichTextMode => richTextMode;

    public bool RichTextEnabled => richTextMode != RichTextMode.None;

    public void SetRichTextMode(RichTextMode mode)
    {
        if (SetProperty(ref richTextMode, mode, nameof(RichTextMode)))
        {
            Settings.RichTextMode = mode;
            OnPropertyChanged(nameof(RichTextEnabled));
        }
    }

    public void AddBlacklistedApp(string processName, string name)
    {
        var identifier = NormalizeProcessName(processName);
        if (identifier.Length == 0 || SelectionBlacklist.Any(app => app.ProcessName == identifier))
        {
            return;
        }
        var updated = SelectionBlacklist.ToList();
        updated.Add(new BlacklistedApp(identifier, name));
        SelectionBlacklist = updated;
        Settings.SelectionBlacklist = updated;
    }

    public void RemoveBlacklistedApp(string processName)
    {
        var remaining = SelectionBlacklist.Where(app => app.ProcessName != processName).ToList();
        if (remaining.Count == SelectionBlacklist.Count)
        {
            return;
        }
        SelectionBlacklist = remaining;
        Settings.SelectionBlacklist = remaining;
    }

    /// <summary>黑名单和兜底名单都按进程的可执行文件名比较，统一成小写。</summary>
    public static string NormalizeProcessName(string processName) => processName.Trim().ToLowerInvariant();

    public void TranslateInput()
    {
        autoTranslateCts?.Cancel();
        Translate(SourceText, TranslationOrigin.Input, InputFormattedText);
    }

    public void UpdateInputFormattedText(string? formattedText)
    {
        if (InputFormattedText == formattedText)
        {
            return;
        }
        InputFormattedText = formattedText;
    }

    public void UpdateSelectionResultMaxLines(int lines)
    {
        var clamped = AppSettings.ClampedTextMaxLines(lines);
        Settings.SelectionResultMaxLines = clamped;
        SelectionResultMaxLines = clamped;
    }

    public void UpdateMainInputMaxLines(int lines)
    {
        var clamped = AppSettings.ClampedTextMaxLines(lines);
        Settings.MainInputMaxLines = clamped;
        MainInputMaxLines = clamped;
    }

    public void UpdateMainOutputMaxLines(int lines)
    {
        var clamped = AppSettings.ClampedTextMaxLines(lines);
        Settings.MainOutputMaxLines = clamped;
        MainOutputMaxLines = clamped;
    }

    /// <summary>展示结果窗前清除上一笔结果，并立即显示本次原文和加载状态。</summary>
    public void PrepareSelectionTranslation(string text, string? formattedText = null)
    {
        autoTranslateCts?.Cancel();
        translationCts?.Cancel();
        translationCts = null;
        if (OutputState(lastOrigin).IsTranslating)
        {
            UpdateOutputState(lastOrigin, state => state.IsTranslating = false);
        }
        var request = new TranslationRequest(text, SourceLanguageCode, TargetLanguageCode, Service, RichTextEnabled ? formattedText : null, RichTextMode);
        UpdateOutputState(TranslationOrigin.Selection, state =>
        {
            state.Result = null;
            state.ErrorMessage = null;
            state.IsTranslating = true;
            state.Request = request;
        });
        lastOrigin = TranslationOrigin.Selection;
    }

    public void TranslateSelection(string text, string? formattedText = null)
        => TranslateSelection(text, formattedText, null);

    internal void TranslateSelection(string text, string? formattedText, SelectionTranslationTrace? trace)
    {
        autoTranslateCts?.Cancel();
        Translate(text, TranslationOrigin.Selection, formattedText, trace: trace);
    }

    public void Retranslate(TranslationOrigin origin)
    {
        autoTranslateCts?.Cancel();
        var request = OutputState(origin).Request;
        if (request is null)
        {
            if (origin == TranslationOrigin.Input)
            {
                TranslateInput();
            }
            return;
        }
        Translate(request.Text, origin, request.NormalizedFormattedText);
    }

    public void CancelTranslation()
    {
        autoTranslateCts?.Cancel();
        autoTranslateCts = null;
        translationCts?.Cancel();
        translationCts = null;
        UpdateOutputState(lastOrigin, state => state.IsTranslating = false);
    }

    public void CopyResult(TranslationOrigin origin)
    {
        var result = Result(origin);
        if (result is null)
        {
            return;
        }

        var plainText = result.IsFormatted
            ? MarkdownTextRenderer.PlainText(result.TranslatedText)
            : result.TranslatedText;
        var data = new DataObject();
        if (result.IsFormatted &&
            MarkdownTextRenderer.ToFlowDocument(result.TranslatedText, fontSize: 13) is FlowDocument rendered)
        {
            var content = new TextRange(rendered.ContentStart, rendered.ContentEnd);
            using var stream = new MemoryStream();
            content.Save(stream, DataFormats.Rtf);
            if (stream.Length > 0)
            {
                data.SetData(DataFormats.Rtf, Encoding.UTF8.GetString(stream.ToArray()));
            }
        }
        data.SetData(DataFormats.UnicodeText, plainText);
        Clipboard.SetDataObject(data, copy: true);
    }

    public void SpeakResult(TranslationOrigin origin)
    {
        var result = Result(origin);
        if (result is null)
        {
            return;
        }
        if (speechSynthesizer.IsSpeaking)
        {
            speechSynthesizer.Stop();
            return;
        }
        var spokenText = result.IsFormatted
            ? MarkdownTextRenderer.PlainText(result.TranslatedText)
            : result.TranslatedText;
        speechSynthesizer.Speak(spokenText, result.TargetLanguageCode);
    }

    public async Task LogoutAsync()
    {
        await Api.LogoutAsync();
        AuthState = AuthState.SignedOut;
    }

    public Language? LanguageFor(string code)
    {
        foreach (var language in Languages)
        {
            if (language.Code == code)
            {
                return language;
            }
        }
        return null;
    }

    private async Task LoadLanguagesAsync()
    {
        try
        {
            var remoteLanguages = await languageClient.FetchLanguagesAsync();
            if (remoteLanguages.Count == 0)
            {
                return;
            }
            Languages = remoteLanguages;
            if (!remoteLanguages.Any(language => language.Code == TargetLanguageCode))
            {
                TargetLanguageCode = TargetLanguagePolicy.DefaultTargetCode(SourceText, remoteLanguages);
            }
        }
        catch (TranslationApiException)
        {
            Languages = LanguageCatalog.FallbackLanguages;
        }
    }

    /// <summary>
    /// 启动时检查登录状态。返回服务端明确给出的状态；
    /// 若始终因网络等原因失败则返回 null（此时不应自动弹登录框）。
    /// </summary>
    private async Task<AuthState?> RefreshAuthAsync()
    {
        AuthState? resolvedState = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0)
            {
                try
                {
                    await Task.Delay(600);
                }
                catch (OperationCanceledException)
                {
                    return resolvedState;
                }
            }
            try
            {
                var state = await Api.AuthStatusAsync();
                if (state.IsSignedIn)
                {
                    AuthState = state;
                    return state;
                }
                // WebView2 尚未就绪等原因可能导致误判未登录，稍后重试确认。
                resolvedState = state;
            }
            catch (Exception)
            {
                // 网络异常、响应无法识别、WebView2 运行时不可用等都算本次检查失败。
                continue;
            }
        }

        AuthState = resolvedState ?? AuthState.SignedOut;
        return resolvedState;
    }

    /// <summary>
    /// 根据文本与源语言修正目标语言：
    /// - 首次使用时按文本推断默认目标；
    /// - 目标语言与源语言相同时（如中文输入、目标仍是中文）自动切换翻译方向。
    /// </summary>
    private void ResolveTargetLanguage(string text)
    {
        var effectiveSource = SourceLanguageCode ?? TargetLanguagePolicy.InferredSourceCode(text);
        if (Settings.TargetLanguageCode is not null && TargetLanguageCode != effectiveSource)
        {
            return;
        }

        var newTarget = TargetLanguagePolicy.DefaultTargetCode(text, Languages);
        if (newTarget == TargetLanguageCode)
        {
            return;
        }
        TargetLanguageCode = newTarget;
        Settings.TargetLanguageCode = newTarget;
    }

    private void Translate(
        string text,
        TranslationOrigin origin,
        string? formattedText,
        bool showsLoginPrompt = true,
        SelectionTranslationTrace? trace = null)
    {
        UpdateOutputState(origin, state => state.ErrorMessage = null);
        ResolveTargetLanguage(text);

        var request = new TranslationRequest(text, SourceLanguageCode, TargetLanguageCode, Service, RichTextEnabled ? formattedText : null, RichTextMode);
        try
        {
            request.Validate();
        }
        catch (TranslationValidationException error)
        {
            trace?.Log("请求校验失败");
            UpdateOutputState(origin, state =>
            {
                state.ErrorMessage = error.Message;
                state.IsTranslating = false;
                state.Result = null;
            });
            return;
        }

        if (AuthState.Kind == AuthStatusKind.Checking && bootstrapTask is not null)
        {
            // 启动时的登录检查尚未完成：等检查结束再决定，
            // 避免检查期间误弹登录框、检查通过后又立刻关闭。
            translationCts?.Cancel();
            UpdateOutputState(origin, state =>
            {
                state.IsTranslating = true;
                state.Result = null;
                state.Request = request;
            });
            lastOrigin = origin;
            lastRequest = request;
            var waitingCts = new CancellationTokenSource();
            translationCts = waitingCts;
            trace?.Log("开始等待登录检查");
            _ = TranslateAfterBootstrapAsync(text, origin, formattedText, showsLoginPrompt, waitingCts, trace);
            return;
        }

        if (!AuthState.IsSignedIn)
        {
            trace?.Log("未登录，翻译未开始");
            if (showsLoginPrompt)
            {
                ActiveSheet = AppSheet.Login;
            }
            UpdateOutputState(origin, state =>
            {
                state.ErrorMessage = TranslationAPIError.NotAuthenticated().Message;
                state.IsTranslating = false;
            });
            return;
        }

        if (OutputState(lastOrigin).IsTranslating)
        {
            UpdateOutputState(lastOrigin, state => state.IsTranslating = false);
        }
        translationCts?.Cancel();
        UpdateOutputState(origin, state =>
        {
            state.IsTranslating = true;
            state.Result = null;
            state.ErrorMessage = null;
            state.Request = request;
        });
        lastOrigin = origin;
        lastRequest = request;
        Settings.TargetLanguageCode = TargetLanguageCode;

        var requestCts = new CancellationTokenSource();
        translationCts = requestCts;
        _ = TranslateAsync(request, origin, requestCts, trace);
    }

    private async Task TranslateAfterBootstrapAsync(
        string text,
        TranslationOrigin origin,
        string? formattedText,
        bool showsLoginPrompt,
        CancellationTokenSource cts,
        SelectionTranslationTrace? trace)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            await WaitForBootstrapAsync();
        }
        catch
        {
            // 启动检查本身不会抛出；这里只是兜底。
        }

        if (cts.IsCancellationRequested)
        {
            trace?.Log("等待登录检查时已取消", started);
            return;
        }
        trace?.Log("登录检查结束", started);
        Translate(text, origin, formattedText, showsLoginPrompt, trace);
    }

    private async Task TranslateAsync(
        TranslationRequest request,
        TranslationOrigin origin,
        CancellationTokenSource cts,
        SelectionTranslationTrace? trace)
    {
        var started = Stopwatch.GetTimestamp();
        trace?.Log($"开始请求翻译服务（{request.Service}）");
        try
        {
            var translated = await TranslateWithTimeoutAsync(request, cts.Token, trace);
            cts.Token.ThrowIfCancellationRequested();
            trace?.Log("翻译服务返回结果", started);
            var updateStarted = Stopwatch.GetTimestamp();
            UpdateOutputState(origin, state =>
            {
                state.Result = translated;
                state.IsTranslating = false;
                state.ErrorMessage = null;
            });
            trace?.Log("结果已更新，等待界面绘制", updateStarted);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            trace?.Log("翻译请求已取消", started);
            // 已被新的翻译请求取代，状态由新任务管理。
        }
        catch (TranslationApiException error)
        {
            if (cts.IsCancellationRequested)
            {
                trace?.Log("翻译请求已取消", started);
                return;
            }
            trace?.Log($"翻译请求失败（{error.Kind}）", started);
            if (error.Kind is TranslationAPIErrorKind.Server or TranslationAPIErrorKind.Http)
            {
                // 服务端拒绝时记录错误码与消息，便于排查接口变更。
                AppLog.Error($"翻译失败（{error.Kind} {error.Code}）", error);
            }
            if (error.Kind == TranslationAPIErrorKind.TimedOut)
            {
                Api.ResetConnection();
            }
            if (TranslationApiException.IsAuthenticationExpired(error))
            {
                AuthState = AuthState.Expired;
                ActiveSheet = AppSheet.Login;
            }
            UpdateOutputState(origin, state =>
            {
                state.ErrorMessage = error.Message;
                state.IsTranslating = false;
            });
        }
        catch (Exception error)
        {
            if (cts.IsCancellationRequested)
            {
                trace?.Log("翻译请求已取消", started);
                return;
            }
            trace?.Log($"翻译请求失败（{error.GetType().Name}）", started);
            UpdateOutputState(origin, state =>
            {
                state.ErrorMessage = error.Message;
                state.IsTranslating = false;
            });
        }
    }

    private async Task<TranslationResult> TranslateWithTimeoutAsync(TranslationRequest request, CancellationToken cancellationToken, SelectionTranslationTrace? trace)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(TranslationTimeout);
        try
        {
            return await Api.TranslateAsync(request, timeoutSource.Token, trace);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw TranslationAPIError.TimedOut();
        }
    }

    private TranslationOutputState OutputState(TranslationOrigin origin) =>
        origin == TranslationOrigin.Input ? inputOutput : selectionOutput;

    private void UpdateOutputState(TranslationOrigin origin, Action<TranslationOutputState> update)
    {
        update(OutputState(origin));
        OnPropertyChanged(origin == TranslationOrigin.Input ? "InputOutput" : "SelectionOutput");
        OnPropertyChanged(origin == TranslationOrigin.Input ? nameof(InputResult) : nameof(SelectionResult));
        OnPropertyChanged(origin == TranslationOrigin.Input ? nameof(InputErrorMessage) : nameof(SelectionErrorMessage));
        OnPropertyChanged(origin == TranslationOrigin.Input ? nameof(IsTranslatingInput) : nameof(IsTranslatingSelection));
        if (origin == TranslationOrigin.Selection)
        {
            OnPropertyChanged(nameof(CurrentDisplayedSourceText));
        }
    }

    /// <summary>输入停止一小段时间后自动翻译；继续输入会重新计时。</summary>
    private void ScheduleAutoTranslate()
    {
        autoTranslateCts?.Cancel();
        var trimmed = SourceText.Trim();
        if (trimmed.Length == 0)
        {
            CancelTranslation();
            return;
        }
        if (TextMetrics.Count(SourceText) > TranslationRequest.MaximumTextLength)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        autoTranslateCts = cts;
        _ = AutoTranslateAsync(trimmed, cts);
    }

    private async Task AutoTranslateAsync(string trimmed, CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(800, cts.Token);
            if (AuthState.Kind == AuthStatusKind.Checking)
            {
                await WaitForBootstrapAsync();
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cts.IsCancellationRequested)
        {
            return;
        }
        // 自动翻译不主动弹登录框，未登录时由界面横幅提示。
        if (!AuthState.IsSignedIn)
        {
            return;
        }
        if (SourceText.Trim() != trimmed)
        {
            return;
        }
        Translate(SourceText, TranslationOrigin.Input, InputFormattedText, showsLoginPrompt: false);
    }

    /// <summary>切换语言 / 翻译服务后立即重新翻译当前内容。</summary>
    private void AutoTranslateAfterConfigurationChange()
    {
        autoTranslateCts?.Cancel();
        // 划词翻译上下文中应继续翻译划词内容，而不是主窗口输入框的
        // sourceText（那可能是更早的历史输入，会把面板的“原文”覆盖掉）。
        if (lastOrigin == TranslationOrigin.Selection && lastRequest is not null)
        {
            Translate(lastRequest.Text, TranslationOrigin.Selection, lastRequest.NormalizedFormattedText, showsLoginPrompt: false);
        }
        else if (!string.IsNullOrWhiteSpace(SourceText))
        {
            Translate(SourceText, TranslationOrigin.Input, InputFormattedText, showsLoginPrompt: false);
        }
        else if (lastRequest is not null)
        {
            Translate(lastRequest.Text, lastOrigin, lastRequest.NormalizedFormattedText, showsLoginPrompt: false);
        }
    }
}
