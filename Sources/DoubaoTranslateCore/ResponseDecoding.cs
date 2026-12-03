using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DoubaoTranslateCore;

public readonly record struct DetectedLanguage(string Code);

public static class APIResponseDecoder
{
    private static readonly string[] TranslationKeys =
    [
        "translation",
        "translated_text",
        "translate_result",
        "translatedText",
        "result",
        "text",
        "content",
        "res",
    ];

    private static readonly string[] DetectedLanguageKeys =
    [
        "detected_language",
        "source_language",
        "source_lang",
        "detected_lang",
    ];

    private static readonly string[] DetectLanguageKeys =
    [
        "detected_language",
        "language",
        "lang",
        "source_language",
        "source_lang",
    ];

    private static readonly string[] MessageKeys = ["msg", "message"];

    public static TranslationResult DecodeTranslation(
        ReadOnlyMemory<byte> data,
        int httpStatus,
        string? logID,
        TranslationRequest request)
    {
        var root = ParseRoot(data);
        Validate(root, httpStatus);

        var translatedText = FindPreferredString(root, TranslationKeys)
            ?? throw TranslationAPIError.InvalidResponse();
        var detectedCode = FindPreferredString(root, DetectedLanguageKeys);

        return new TranslationResult(
            SourceText: request.NormalizedText,
            TranslatedText: translatedText.Trim(),
            DetectedSourceLanguageCode: detectedCode,
            TargetLanguageCode: request.TargetLanguageCode,
            Service: request.Service,
            LogID: logID,
            IsFormatted: request.NormalizedFormattedText is not null);
    }

    public static DetectedLanguage DecodeDetectedLanguage(ReadOnlyMemory<byte> data, int httpStatus)
    {
        var root = ParseRoot(data);
        Validate(root, httpStatus);
        var code = FindPreferredString(root, DetectLanguageKeys)
            ?? throw TranslationAPIError.InvalidResponse();
        return new DetectedLanguage(code);
    }

    public static AuthState DecodeAuth(ReadOnlyMemory<byte> data, int httpStatus)
    {
        var root = ParseRoot(data);
        Validate(root, httpStatus);

        if (root is not JsonObject body)
        {
            throw TranslationAPIError.InvalidResponse();
        }

        var dataObject = body["data"] as JsonObject;
        var userID = StringValue(dataObject?["user_id_str"]) ?? StringValue(body["user_id_str"]);
        if (string.IsNullOrEmpty(userID) || userID == "0")
        {
            return AuthState.SignedOut;
        }
        var name = StringValue(dataObject?["name"]) ?? StringValue(dataObject?["nickname"]);
        return AuthState.SignedIn(name);
    }

    private static JsonNode ParseRoot(ReadOnlyMemory<byte> data)
    {
        try
        {
            // 与 JSONSerialization 的默认行为一致：顶层必须是对象或数组。
            if (JsonHelper.ParseRoot(data) is var root and (JsonObject or JsonArray))
            {
                return root;
            }
        }
        catch (JsonException)
        {
            // 落到下面统一抛出 invalidResponse。
        }

        throw TranslationAPIError.InvalidResponse();
    }

    private static void Validate(JsonNode root, int httpStatus)
    {
        if (httpStatus < 200 || httpStatus >= 300)
        {
            throw TranslationAPIError.Http(httpStatus, FindPreferredString(root, MessageKeys) ?? "");
        }

        if (root is not JsonObject body)
        {
            return;
        }

        var code = IntValue(body["code"]) ?? IntValue(body["status_code"]);
        if (code is null || code == 0)
        {
            return;
        }
        if (code == 710_012_001)
        {
            throw TranslationAPIError.AuthenticationExpired();
        }
        throw TranslationAPIError.Server(code.Value, FindPreferredString(root, MessageKeys) ?? "");
    }

    private static string? FindPreferredString(JsonNode? value, string[] keys)
    {
        foreach (var key in keys)
        {
            if (FindString(value, key) is string found)
            {
                return found;
            }
        }
        return null;
    }

    private static string? FindString(JsonNode? value, string targetKey)
    {
        if (value is JsonObject dictionary)
        {
            foreach (var (key, child) in dictionary)
            {
                if (string.Equals(key, targetKey, StringComparison.OrdinalIgnoreCase))
                {
                    var text = StringValue(child);
                    if (!string.IsNullOrEmpty(text))
                    {
                        return text;
                    }
                }
            }
            foreach (var child in Children(dictionary))
            {
                if (FindString(child, targetKey) is string found)
                {
                    return found;
                }
            }
        }
        else if (value is JsonArray array)
        {
            foreach (var child in array)
            {
                if (FindString(child, targetKey) is string found)
                {
                    return found;
                }
            }
        }
        return null;
    }

    private static List<JsonNode?> Children(JsonObject dictionary)
    {
        var children = new List<JsonNode?>(dictionary.Count);
        foreach (var (_, child) in dictionary)
        {
            children.Add(child);
        }
        return children;
    }

    /// <summary>字符串原样返回，数字和布尔值转为文本（对应 NSNumber.stringValue）。</summary>
    internal static string? StringValue(JsonNode? value)
    {
        if (value is not JsonValue jsonValue)
        {
            return null;
        }
        var element = jsonValue.GetValue<JsonElement>();
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => NumberAsString(element),
            JsonValueKind.True => "1",
            JsonValueKind.False => "0",
            _ => null,
        };
    }

    private static string NumberAsString(JsonElement element)
    {
        if (element.TryGetInt64(out var integer))
        {
            return integer.ToString(CultureInfo.InvariantCulture);
        }
        if (element.TryGetDecimal(out var decimalNumber))
        {
            return decimalNumber.ToString(CultureInfo.InvariantCulture);
        }
        return element.GetRawText();
    }

    /// <summary>整数或整数字符串，其他类型返回 null。</summary>
    internal static int? IntValue(JsonNode? value)
    {
        if (value is not JsonValue jsonValue)
        {
            return null;
        }
        var element = jsonValue.GetValue<JsonElement>();
        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.TryGetInt32(out var number) ? number : null;
        }
        if (element.ValueKind == JsonValueKind.String)
        {
            return int.TryParse(element.GetString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
                ? number
                : null;
        }
        return null;
    }
}
