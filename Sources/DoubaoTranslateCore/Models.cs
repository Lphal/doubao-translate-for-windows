using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DoubaoTranslateCore;

/// <summary>翻译服务。枚举名与豆包插件接口中的原始值一致。</summary>
public enum TranslationService
{
    Huoshan,
    Doubao,
    Microsoft,
}

public static class TranslationServiceExtensions
{
    public static readonly IReadOnlyList<TranslationService> AllCases =
    [
        TranslationService.Huoshan,
        TranslationService.Doubao,
        TranslationService.Microsoft,
    ];

    public static string DisplayName(this TranslationService service) => service switch
    {
        TranslationService.Huoshan => "火山翻译",
        TranslationService.Doubao => "豆包翻译",
        TranslationService.Microsoft => "微软翻译",
        _ => service.ToString(),
    };

    /// <summary>
    /// 豆包 Web/插件接口对翻译引擎的取值（见插件源码 Uk 枚举）：
    /// "0" 火山翻译、"1" 豆包 LLM 翻译、"3" 微软翻译。
    /// 传其他值（包括原始值）服务端会静默回退到火山引擎。
    /// </summary>
    public static string ServiceCode(this TranslationService service) => service switch
    {
        TranslationService.Huoshan => "0",
        TranslationService.Doubao => "1",
        TranslationService.Microsoft => "3",
        _ => "0",
    };

    /// <summary>持久化用的原始值，与 Mac 版的枚举原始值一致。</summary>
    public static string RawValue(this TranslationService service) => service switch
    {
        TranslationService.Huoshan => "huoshan",
        TranslationService.Doubao => "doubao",
        TranslationService.Microsoft => "microsoft",
        _ => "doubao",
    };

    public static TranslationService? FromRawValue(string? rawValue) => rawValue switch
    {
        "huoshan" => TranslationService.Huoshan,
        "doubao" => TranslationService.Doubao,
        "microsoft" => TranslationService.Microsoft,
        _ => null,
    };
}

/// <summary>按用户感知的字符（字素簇）计数，对应 Swift 的 <c>String.count</c>。</summary>
public static class TextMetrics
{
    public static int Count(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }
        return new StringInfo(text).LengthInTextElements;
    }
}

public sealed record Language(string Code, string Name, string NativeName)
{
    public string DetailLabel => Name == NativeName ? Name : $"{Name} · {NativeName}";
}

public sealed record TranslationRequest(
    string Text,
    string? SourceLanguageCode,
    string TargetLanguageCode,
    TranslationService Service,
    string? FormattedText = null,
    RichTextMode RichTextMode = RichTextMode.Enhanced)
{
    public const int MaximumTextLength = 10_000;

    public string NormalizedText => Text.Trim();

    /// <summary>
    /// 富文本格式只在原文确实带有结构时使用，避免普通文本中的
    /// Markdown 符号被翻译服务误认为格式语法。
    /// </summary>
    public string? NormalizedFormattedText
    {
        get
        {
            if (FormattedText is null)
            {
                return null;
            }
            var formatted = FormattedText.Trim();
            if (formatted.Length == 0 || formatted == NormalizedText)
            {
                return null;
            }
            return formatted;
        }
    }

    public string ApiText => NormalizedFormattedText ?? NormalizedText;

    public void Validate()
    {
        if (NormalizedText.Length == 0)
        {
            throw new TranslationValidationException(TranslationValidationErrorCode.EmptyText);
        }
        if (TextMetrics.Count(NormalizedText) > MaximumTextLength)
        {
            throw new TranslationValidationException(TranslationValidationErrorCode.TextTooLong);
        }
        if (TargetLanguageCode.Length == 0)
        {
            throw new TranslationValidationException(TranslationValidationErrorCode.MissingTargetLanguage);
        }
    }
}

public enum TranslationValidationErrorCode
{
    EmptyText,
    TextTooLong,
    MissingTargetLanguage,
}

public sealed class TranslationValidationException : Exception
{
    public TranslationValidationException(TranslationValidationErrorCode code)
        : base(Describe(code))
    {
        Code = code;
    }

    public TranslationValidationErrorCode Code { get; }

    private static string Describe(TranslationValidationErrorCode code) => code switch
    {
        TranslationValidationErrorCode.EmptyText => "请输入要翻译的文字",
        TranslationValidationErrorCode.TextTooLong => $"单次最多翻译 {TranslationRequest.MaximumTextLength} 个字符",
        TranslationValidationErrorCode.MissingTargetLanguage => "请选择目标语言",
        _ => code.ToString(),
    };
}

public sealed record TranslationResult(
    string SourceText,
    string TranslatedText,
    string? DetectedSourceLanguageCode,
    string TargetLanguageCode,
    TranslationService Service,
    string? LogID,
    bool IsFormatted = false);

public enum AuthStatusKind
{
    Checking,
    SignedOut,
    SignedIn,
    Expired,
}

/// <summary>登录状态；<see cref="SignedIn"/> 附带显示名称。</summary>
public readonly record struct AuthState(AuthStatusKind Kind, string? DisplayName = null)
{
    public static readonly AuthState Checking = new(AuthStatusKind.Checking);

    public static readonly AuthState SignedOut = new(AuthStatusKind.SignedOut);

    public static readonly AuthState Expired = new(AuthStatusKind.Expired);

    public static AuthState SignedIn(string? displayName) => new(AuthStatusKind.SignedIn, displayName);

    public bool IsSignedIn => Kind == AuthStatusKind.SignedIn;
}

public enum TranslationAPIErrorKind
{
    NotReady,
    NotAuthenticated,
    AuthenticationExpired,
    InvalidResponse,
    Server,
    Http,
    Disconnected,
    TimedOut,
}

public sealed class TranslationApiException : Exception
{
    private TranslationApiException(TranslationAPIErrorKind kind, int code, string message)
        : base(message)
    {
        Kind = kind;
        Code = code;
    }

    public TranslationAPIErrorKind Kind { get; }

    /// <summary>服务端错误码或 HTTP 状态码。</summary>
    public int Code { get; }

    /// <summary>是否表示登录已过期（包含服务端错误码 710012001）。</summary>
    public static bool IsAuthenticationExpired(Exception error) =>
        error is TranslationApiException { Kind: TranslationAPIErrorKind.AuthenticationExpired };

    internal static TranslationApiException Create(TranslationAPIErrorKind kind, int code, string message) =>
        new(kind, code, message);
}

/// <summary>翻译接口错误，文案与 Mac 版一致。</summary>
public static class TranslationAPIError
{
    public static TranslationApiException NotReady() =>
        TranslationApiException.Create(TranslationAPIErrorKind.NotReady, 0, "翻译服务尚未准备好，请稍后重试");

    public static TranslationApiException NotAuthenticated() =>
        TranslationApiException.Create(TranslationAPIErrorKind.NotAuthenticated, 0, "请先登录豆包账号");

    public static TranslationApiException AuthenticationExpired() =>
        TranslationApiException.Create(TranslationAPIErrorKind.AuthenticationExpired, 710_012_001, "豆包登录已过期，请重新登录");

    public static TranslationApiException InvalidResponse() =>
        TranslationApiException.Create(TranslationAPIErrorKind.InvalidResponse, 0, "翻译服务返回了无法识别的数据");

    public static TranslationApiException Server(int code, string message) =>
        TranslationApiException.Create(
            TranslationAPIErrorKind.Server,
            code,
            message.Length == 0 ? "翻译服务暂时不可用" : message);

    public static TranslationApiException Http(int status, string message) =>
        TranslationApiException.Create(
            TranslationAPIErrorKind.Http,
            status,
            message.Length == 0 ? $"网络请求失败（HTTP {status}）" : message);

    public static TranslationApiException Disconnected() =>
        TranslationApiException.Create(TranslationAPIErrorKind.Disconnected, 0, "无法连接豆包服务，请检查网络");

    public static TranslationApiException TimedOut() =>
        TranslationApiException.Create(TranslationAPIErrorKind.TimedOut, 0, "翻译请求超时，请重试");
}

public static class TargetLanguagePolicy
{
    public static string DefaultTargetCode(string text, IReadOnlyList<Language> availableLanguages)
    {
        var preferredCode = ContainsCJK(text) ? "en" : "zh";
        foreach (var language in availableLanguages)
        {
            if (language.Code == preferredCode)
            {
                return preferredCode;
            }
        }
        return availableLanguages.Count > 0 ? availableLanguages[0].Code : preferredCode;
    }

    /// <summary>根据文本字符粗略推断源语言（仅用于判断翻译方向，不替代服务端检测）。</summary>
    public static string InferredSourceCode(string text) => ContainsCJK(text) ? "zh" : "en";

    public static bool ContainsCJK(string text)
    {
        foreach (var value in text)
        {
            if ((value >= 0x3400 && value <= 0x4DBF) ||
                (value >= 0x4E00 && value <= 0x9FFF) ||
                (value >= 0xF900 && value <= 0xFAFF))
            {
                return true;
            }
        }
        return false;
    }
}
