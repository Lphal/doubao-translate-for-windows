using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DoubaoTranslateCore;

public static class ArticleStreamTranslationParser
{
    private readonly record struct Item(int? Index, string? Text);

    public static TranslationResult Parse(string body, string? logID, TranslationRequest request)
    {
        try
        {
            return APIResponseDecoder.DecodeTranslation(Encoding.UTF8.GetBytes(body), 200, logID, request);
        }
        catch (TranslationApiException)
        {
            // 不是单个 JSON 响应，回退到 SSE 事件流解析。
        }

        var translatedItems = new Dictionary<int, string>();
        var unindexedFragments = new List<string>();
        int? errorCode = null;
        var errorMessage = "";
        string? detectedLanguageCode = null;

        foreach (var payload in Payloads(body))
        {
            if (payload == "[DONE]")
            {
                continue;
            }

            JsonNode? root;
            try
            {
                root = JsonNode.Parse(payload);
            }
            catch (JsonException)
            {
                continue;
            }

            if (FindInt(root, "code") is int code)
            {
                errorCode = code;
                errorMessage = FindString(root, "msg") ?? FindString(root, "message") ?? "";
                continue;
            }

            detectedLanguageCode ??= FindString(root, "detect_lang");

            if (FindItems(root) is not List<Item> items)
            {
                continue;
            }
            foreach (var item in items)
            {
                if (item.Text is not { Length: > 0 } fragment)
                {
                    continue;
                }
                if (item.Index is int index)
                {
                    translatedItems[index] = fragment;
                }
                else
                {
                    unindexedFragments.Add(fragment);
                }
            }
        }

        if (errorCode is int failedCode)
        {
            if (failedCode == 710_012_001)
            {
                throw TranslationAPIError.AuthenticationExpired();
            }
            throw TranslationAPIError.Server(failedCode, errorMessage);
        }

        var indexedText = string.Join(
            "",
            translatedItems.Keys.OrderBy(key => key).Select(index => translatedItems[index]));
        var text = (indexedText + string.Join("", unindexedFragments)).Trim();
        if (text.Length == 0)
        {
            throw TranslationAPIError.InvalidResponse();
        }

        return new TranslationResult(
            SourceText: request.NormalizedText,
            TranslatedText: text,
            DetectedSourceLanguageCode: detectedLanguageCode,
            TargetLanguageCode: request.TargetLanguageCode,
            Service: request.Service,
            LogID: logID,
            IsFormatted: request.NormalizedFormattedText is not null);
    }

    private static List<string> Payloads(string body)
    {
        var blocks = body.Replace("\r\n", "\n").Replace('\r', '\n').Split(new[] { "\n\n" }, StringSplitOptions.None);
        if (blocks.Any(block => block.IndexOf("data:", StringComparison.Ordinal) >= 0))
        {
            var payloads = new List<string>();
            foreach (var block in blocks)
            {
                var lines = SplitLines(block)
                    .Where(line => line.StartsWith("data:", StringComparison.Ordinal))
                    .Select(line => line.Substring(5).Trim())
                    .Where(line => line.Length > 0)
                    .ToList();
                if (lines.Count > 0)
                {
                    payloads.Add(string.Join("\n", lines));
                }
            }
            return payloads;
        }

        return SplitLines(body)
            .Select(line => line.StartsWith("data:", StringComparison.Ordinal) ? line.Substring(5).Trim() : line.Trim())
            .Where(line => line.Length > 0)
            .ToList();
    }

    private static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character is '\n' or '\r' or '\u0085' or '\u2028' or '\u2029')
            {
                AddLine(lines, text, start, index);
                if (character == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                {
                    index++;
                }
                start = index + 1;
            }
        }
        AddLine(lines, text, start, text.Length);
        return lines;
    }

    private static void AddLine(List<string> lines, string text, int start, int end)
    {
        if (end > start)
        {
            lines.Add(text.Substring(start, end - start));
        }
    }

    private static List<Item>? FindItems(JsonNode? value)
    {
        if (value is JsonObject dictionary)
        {
            if (dictionary["items"] is JsonArray rows && rows.All(row => row is JsonObject))
            {
                return rows
                    .Select(row => new Item(
                        Index: APIResponseDecoder.IntValue(row!["index"]),
                        Text: APIResponseDecoder.StringValue(row!["res"]) ?? APIResponseDecoder.StringValue(row!["text"])))
                    .ToList();
            }
            foreach (var (_, child) in dictionary)
            {
                if (FindItems(child) is List<Item> items)
                {
                    return items;
                }
            }
        }
        else if (value is JsonArray array)
        {
            foreach (var child in array)
            {
                if (FindItems(child) is List<Item> items)
                {
                    return items;
                }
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
                    if (APIResponseDecoder.StringValue(child) is string text)
                    {
                        return text;
                    }
                }
            }
            foreach (var (_, child) in dictionary)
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

    /// <summary>只返回非零值，避免把 <c>code: 0</c> 当作错误。</summary>
    private static int? FindInt(JsonNode? value, string targetKey)
    {
        if (value is JsonObject dictionary)
        {
            foreach (var (key, child) in dictionary)
            {
                if (string.Equals(key, targetKey, StringComparison.OrdinalIgnoreCase))
                {
                    if (APIResponseDecoder.IntValue(child) is int number && number != 0)
                    {
                        return number;
                    }
                }
            }
            foreach (var (_, child) in dictionary)
            {
                if (FindInt(child, targetKey) is int found)
                {
                    return found;
                }
            }
        }
        else if (value is JsonArray array)
        {
            foreach (var child in array)
            {
                if (FindInt(child, targetKey) is int found)
                {
                    return found;
                }
            }
        }
        return null;
    }
}
