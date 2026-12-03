using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DoubaoTranslateCore;

public static class LanguageCatalog
{
    public static readonly IReadOnlyList<Language> FallbackLanguages =
    [
        new Language("en", "英语", "English"),
        new Language("ar", "阿拉伯语", "العربية"),
        new Language("de", "德语", "Deutsch"),
        new Language("es", "墨西哥西班牙语", "Español"),
        new Language("es-ES", "欧洲西班牙语", "Español (España)"),
        new Language("fil", "菲律宾语", "Filipino"),
        new Language("fr", "法语", "Français"),
        new Language("id", "印度尼西亚语", "Bahasa Indonesia"),
        new Language("it", "意大利语", "Italiano"),
        new Language("ja", "日语", "日本語"),
        new Language("ko", "韩语", "한국어"),
        new Language("ms", "马来语", "Bahasa Melayu"),
        new Language("pt", "葡萄牙语", "Português"),
        new Language("ru", "俄罗斯语", "Русский"),
        new Language("th", "泰语", "แบบไทย"),
        new Language("uz", "乌兹别克语", "Oʻzbek"),
        new Language("vi", "越南语", "Tiếng Việt"),
        new Language("zh", "简体中文", "中文（简体）"),
        new Language("zh-Hant", "繁体中文", "中文 (繁體)"),
    ];
}

public sealed class TranslationLanguageResponseParser
{
    private static readonly string[] CandidateKeys = ["0", "1", "2", "3"];

    public List<Language> Parse(ReadOnlyMemory<byte> data)
    {
        JsonNode? root;
        try
        {
            root = JsonHelper.ParseRoot(data);
        }
        catch (JsonException)
        {
            throw TranslationAPIError.InvalidResponse();
        }

        if (root is not JsonObject body ||
            body["data"] is not JsonObject dataObject ||
            dataObject["service_languages"] is not JsonObject serviceLanguages)
        {
            throw TranslationAPIError.InvalidResponse();
        }

        foreach (var key in CandidateKeys)
        {
            if (serviceLanguages[key] is not JsonArray rows)
            {
                continue;
            }

            var languages = new List<Language>();
            foreach (var node in rows)
            {
                if (node is not JsonObject row)
                {
                    continue;
                }
                if (row["language_code"] is JsonValue code &&
                    code.TryGetValue(out string? codeText) &&
                    row["language"] is JsonValue name &&
                    name.TryGetValue(out string? nameText) &&
                    row["language_loc"] is JsonValue nativeName &&
                    nativeName.TryGetValue(out string? nativeNameText))
                {
                    languages.Add(new Language(codeText, nameText, nativeNameText));
                }
            }
            if (languages.Count > 0)
            {
                return languages;
            }
        }

        throw TranslationAPIError.InvalidResponse();
    }
}

/// <summary>Core 里共用的 JSON 解析入口。</summary>
internal static class JsonHelper
{
    /// <summary>按 UTF-8 字节解析；顶层不是对象或数组时返回该值（由调用方决定如何处理）。</summary>
    public static JsonNode? ParseRoot(ReadOnlyMemory<byte> data)
    {
        var reader = new Utf8JsonReader(data.Span);
        return JsonNode.Parse(ref reader);
    }
}
