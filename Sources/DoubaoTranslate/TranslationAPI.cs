using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DoubaoTranslateCore;

namespace DoubaoTranslate;

/// <summary>
/// 豆包翻译接口适配层（对应 Mac 版 TranslationAPI.swift）。
/// 登录态平时保存在本地加密缓存里，只有打开登录页时才启动 WebView2：
/// 请求前从缓存（登录页打开时从 WebView2）读 Cookie 拼成 Cookie 头，
/// 响应里的 Set-Cookie 再写回缓存，与登录页共用同一份登录态。
/// </summary>
public sealed class TranslationAPI : ObservableObject
{
    public static readonly Uri LoginURL = new("https://www.doubao.com/browser-extension/login?onboarding=false");

    private const string InstanceIDKey = "requestInstanceID";
    private const string BaseURL = "https://www.doubao.com";
    private const string AuthPath = "/passport/account/info/v2/";
    private const string ArticleTranslatePath = "/samantha/plugin/stream_article_translate";
    private const string DetectLanguagePath = "/samantha/plugin/detect_lang";

    /// <summary>WebView2 不可用时的兜底 UA；正常情况下使用 WebView2 报告的真实值。</summary>
    private const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
        "Chrome/140.0.0.0 Safari/537.36 Edg/140.0.0.0";

    /// <summary>整个请求（含响应体）的硬上限，对应 URLSession 的 timeoutIntervalForResource。</summary>
    private static readonly TimeSpan ResourceTimeout = TimeSpan.FromSeconds(45);

    private readonly AppSettings settings;
    private readonly WebView2CookieStore cookieStore;
    private readonly string webTabID;
    private HttpClient client;
    private string instanceID;
    private string userAgent = DefaultUserAgent;
    private AuthState authState = AuthState.Checking;
    private bool hasAttemptedAuthentication;

    public TranslationAPI(AppSettings settings, WebView2CookieStore cookieStore)
    {
        this.settings = settings;
        this.cookieStore = cookieStore;
        client = CreateClient();
        webTabID = Guid.NewGuid().ToString().ToUpperInvariant();
        instanceID = settings.Store.GetString(InstanceIDKey) ?? GenerateInstanceID();
        settings.Store.SetString(InstanceIDKey, instanceID);
    }

    public static TranslationAPI Shared { get; } = new(
        AppSettings.Default,
        new WebView2CookieStore(
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DoubaoTranslate",
                "WebView2"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DoubaoTranslate",
                "session-cookies.dat")));

    public WebView2CookieStore CookieStore => cookieStore;

    public AuthState AuthState
    {
        get => authState;
        private set => SetProperty(ref authState, value);
    }

    public bool HasAttemptedAuthentication
    {
        get => hasAttemptedAuthentication;
        private set => SetProperty(ref hasAttemptedAuthentication, value);
    }

    /// <summary>与登录页保持一致的 User-Agent：WebView2 就绪后取它的真实值。</summary>
    public string UserAgent
    {
        get => userAgent;
        set => SetProperty(ref userAgent, value);
    }

    /// <summary>长时间闲置或系统休眠后，连接池里的连接可能已失效；超时后重建，让下一次翻译从新连接开始。</summary>
    public void ResetConnection()
    {
        client.Dispose();
        client = CreateClient();
    }

    public async Task<AuthState> AuthStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // 不在这里等待 WebView2：未登录页打开时请求使用本地 Cookie 缓存。
            var result = await FetchAsync(AuthPath, HttpMethod.Get, body: null, cancellationToken);
            var state = APIResponseDecoder.DecodeAuth(result.BodyBytes, result.Status);
            AuthState = state;
            return state;
        }
        catch (TranslationApiException error) when (error.Kind == TranslationAPIErrorKind.AuthenticationExpired)
        {
            AuthState = AuthState.SignedOut;
            return AuthState.SignedOut;
        }
        finally
        {
            HasAttemptedAuthentication = true;
        }
    }

    public async Task<TranslationResult> TranslateAsync(
        TranslationRequest request,
        CancellationToken cancellationToken = default)
        => await TranslateAsync(request, cancellationToken, null);

    internal async Task<TranslationResult> TranslateAsync(
        TranslationRequest request,
        CancellationToken cancellationToken,
        SelectionTranslationTrace? trace)
    {
        request.Validate();

        try
        {
            if (request.RichTextMode == RichTextMode.Enhanced &&
                request.NormalizedFormattedText is { } formatted &&
                (Regex.IsMatch(formatted, @"(?m)^#{1,6} ") ||
                 Regex.IsMatch(formatted, @"\[[^\]]+\]\((?:\\.|[^)])+\)")))
            {
                var blocks = Regex.Split(formatted, @"\r?\n\s*\r?\n");
                using var limiter = new SemaphoreSlim(3, 3);
                using var batchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var blockTasks = blocks.Where(block => !string.IsNullOrWhiteSpace(block)).Select(TranslateBlockAsync).ToArray();
                var translated = await Task.WhenAll(blockTasks);
                if (translated.Length > 0)
                {
                    return translated[0].Result with
                    {
                        SourceText = request.NormalizedText,
                        TranslatedText = string.Join("\n\n", translated.Select(item => item.Text)),
                        IsFormatted = true
                    };
                }

                async Task<TranslationResult> TranslatePartAsync(TranslationRequest partRequest)
                {
                    await limiter.WaitAsync(batchCts.Token);
                    try
                    {
                        return await TranslateUsingArticleStreamAsync(partRequest, batchCts.Token, trace);
                    }
                    catch
                    {
                        batchCts.Cancel();
                        throw;
                    }
                    finally
                    {
                        limiter.Release();
                    }
                }

                async Task<(string Text, TranslationResult Result)> TranslateBlockAsync(string block)
                {
                    var heading = Regex.Match(block, @"^(#{1,6})\s+(.+)$", RegexOptions.Singleline);
                    var text = heading.Success ? heading.Groups[2].Value : block;
                    var links = Regex.Matches(text, @"\[([^\]]+)\]\(((?:\\.|[^)])+)\)");
                    if (links.Count == 0)
                    {
                        var plain = MarkdownTextRenderer.PlainText(text);
                        var part = await TranslatePartAsync(request with { Text = plain, FormattedText = heading.Success ? null : text });
                        return (heading.Success ? heading.Groups[1].Value + " " + part.TranslatedText : part.TranslatedText, part);
                    }

                    var fragments = new List<Task<(string Text, TranslationResult? Result)>>();
                    var position = 0;
                    foreach (Match link in links)
                    {
                        fragments.Add(TranslateFragmentAsync(text[position..link.Index], false));
                        fragments.Add(WrapLinkAsync(TranslateFragmentAsync(link.Groups[1].Value, true), link.Groups[2].Value));
                        position = link.Index + link.Length;
                    }
                    fragments.Add(TranslateFragmentAsync(text[position..], false));
                    var parts = await Task.WhenAll(fragments);
                    var first = parts.Select(part => part.Result).FirstOrDefault(part => part is not null);
                    if (first is null) throw TranslationAPIError.InvalidResponse();
                    var assembled = string.Concat(parts.Select(part => part.Text));
                    return (heading.Success ? heading.Groups[1].Value + " " + assembled : assembled, first);

                    async Task<(string Text, TranslationResult? Result)> TranslateFragmentAsync(string fragment, bool escapeLinkText)
                    {
                        var content = fragment.Trim();
                        if (content.Length == 0)
                        {
                            return (fragment, null);
                        }
                        var start = fragment.IndexOf(content, StringComparison.Ordinal);
                        var part = await TranslatePartAsync(request with { Text = MarkdownTextRenderer.PlainText(content), FormattedText = null });
                        var value = part.TranslatedText;
                        if (escapeLinkText) value = value.Replace("\\", "\\\\").Replace("[", "\\[").Replace("]", "\\]");
                        return (fragment[..start] + value + fragment[(start + content.Length)..], part);
                    }

                    async Task<(string Text, TranslationResult? Result)> WrapLinkAsync(Task<(string Text, TranslationResult? Result)> fragment, string url)
                    {
                        var result = await fragment;
                        return ("[" + result.Text + "](" + url + ")", result.Result);
                    }
                }
            }
            return await TranslateUsingArticleStreamAsync(request, cancellationToken, trace);
        }
        catch (TranslationApiException error) when (error.Kind == TranslationAPIErrorKind.AuthenticationExpired)
        {
            AuthState = AuthState.Expired;
            throw;
        }
    }

    public async Task<DetectedLanguage> DetectLanguageAsync(
        string text,
        CancellationToken cancellationToken = default)
    {
        var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["raw_text"] = text });
        var response = await FetchAsync(
            DetectLanguagePath,
            HttpMethod.Post,
            Encoding.UTF8.GetBytes(body),
            cancellationToken);
        return APIResponseDecoder.DecodeDetectedLanguage(response.BodyBytes, response.Status);
    }

    public async Task LogoutAsync()
    {
        await cookieStore.DeleteDoubaoCookiesAsync();
        AuthState = AuthState.SignedOut;
    }

    private async Task<TranslationResult> TranslateUsingArticleStreamAsync(
        TranslationRequest request,
        CancellationToken cancellationToken,
        SelectionTranslationTrace? trace)
    {
        var body = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["raw_text"] = new[] { request.ApiText },
            ["target_lang"] = request.TargetLanguageCode,
            ["translate_service"] = request.Service.ServiceCode(),
            ["scene"] = 0,
        });
        var response = await FetchAsync(
            ArticleTranslatePath,
            HttpMethod.Post,
            Encoding.UTF8.GetBytes(body),
            cancellationToken,
            trace);
        var parseStarted = Stopwatch.GetTimestamp();
        var bodyText = Encoding.UTF8.GetString(response.BodyBytes);
        try { return ArticleStreamTranslationParser.Parse(bodyText, response.LogID, request); }
        finally { trace?.Log("翻译响应解析结束", parseStarted); }
    }

    private sealed record HttpFetchResult(int Status, string? LogID, byte[] BodyBytes);

    private async Task<HttpFetchResult> FetchAsync(
        string path,
        HttpMethod method,
        byte[]? body,
        CancellationToken cancellationToken,
        SelectionTranslationTrace? trace = null)
    {
        var requestNumber = trace?.NextHttpRequest();
        var parameters = new Dictionary<string, string>
        {
            ["aid"] = "586864",
            ["real_aid"] = "586864",
            ["device_platform"] = "web",
            ["language"] = "zh",
            ["browser_language"] = CultureInfo.CurrentUICulture.Name,
            ["pkg_type"] = "release_version",
            ["device_id"] = instanceID,
            ["tea_uuid"] = instanceID,
            ["web_id"] = instanceID,
            ["web_tab_id"] = webTabID,
            ["region"] = "cn",
            ["sys_region"] = "cn",
            ["version"] = "1.38.0",
            ["version_code"] = "20800",
            ["samantha_web"] = "1",
            ["use-olympus-account"] = "1",
            ["is_new_user"] = "0",
        };
        var query = string.Join("&", parameters
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
        var url = new Uri(new Uri(BaseURL), path + "?" + query);

        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            // Content-Type 属于内容头，必须设在 Content 上；
            // 设在 HttpRequestMessage.Headers 上会被静默忽略，服务端会因此回 reject。
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        request.Headers.TryAddWithoutValidation("Agw-Js-Conv", "str");
        request.Headers.TryAddWithoutValidation("Origin", "https://www.doubao.com");
        request.Headers.TryAddWithoutValidation("Referer", "https://www.doubao.com/browser-extension/welcome");
        request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");

        var cookieStarted = Stopwatch.GetTimestamp();
        string? cookieHeader;
        try { cookieHeader = await cookieStore.BuildCookieHeaderAsync(url); }
        finally { trace?.Log($"HTTP 请求 {requestNumber}：准备登录信息结束", cookieStarted); }
        if (!string.IsNullOrEmpty(cookieHeader))
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
        }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(ResourceTimeout);
        var token = timeoutSource.Token;

        HttpResponseMessage response;
        byte[] data;
        var httpStarted = Stopwatch.GetTimestamp();
        var httpOutcome = "未完成";
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, token);
            httpOutcome = $"状态码 {(int)response.StatusCode}";
            data = await response.Content.ReadAsByteArrayAsync();
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            httpOutcome = $"失败 {error.GetType().Name}";
            throw TranslationAPIError.Disconnected();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            httpOutcome = "超时";
            // 到达资源超时，同样按网络异常处理。
            throw TranslationAPIError.Disconnected();
        }
        catch (OperationCanceledException)
        {
            httpOutcome = "已取消";
            throw;
        }
        finally
        {
            trace?.Log($"HTTP 请求 {requestNumber}：发送及完整响应结束（{httpOutcome}）", httpStarted);
        }

        using (response)
        {
            if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
            {
                var storeStarted = Stopwatch.GetTimestamp();
                await cookieStore.StoreSetCookiesAsync(setCookies, url.Host);
                trace?.Log($"HTTP 请求 {requestNumber}：保存登录状态完成", storeStarted);
            }
            var logID = response.Headers.TryGetValues("x-tt-logid", out var logValues)
                ? logValues.FirstOrDefault()
                : null;
            var result = new HttpFetchResult((int)response.StatusCode, logID, data);
            if (result.Status is < 200 or >= 300)
            {
                // 只记录状态码和响应片段，不记录 Cookie 等敏感信息。
                AppLog.Error(
                    "HTTP " + result.Status + " " + path,
                    new InvalidOperationException(Snippet(result.BodyBytes)));
            }
            return result;
        }
    }

    private static string Snippet(byte[] body)
    {
        var text = Encoding.UTF8.GetString(body);
        return text.Length <= 500 ? text : text[..500];
    }

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>与插件一致的设备号形态：两个 9 位随机数拼接后补一个 0。</summary>
    private static string GenerateInstanceID()
    {
        var first = FrameworkCompat.RandomInt32(100_000_000, 1_000_000_000);
        var second = FrameworkCompat.RandomInt32(100_000_000, 1_000_000_000);
        return $"{first}{second}0";
    }
}
