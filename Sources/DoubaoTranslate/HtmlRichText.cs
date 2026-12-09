using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace DoubaoTranslate;

/// <summary>
/// 剪贴板 HTML（"HTML Format"）→ FlowDocument，对应 Mac 版的 NSAttributedString(fromHTML:)。
/// 浏览器、Word 等写入剪贴板的 HTML 片段格式固定，这里只做一个容错的小解析器，
/// 识别标题、段落、列表和常见的行内样式，足够推断出粗体 / 斜体 / 代码 / 链接 / 标题。
/// </summary>
internal static class HtmlRichText
{
    /// <summary>浏览器默认正文字号；未显式指定字号的文字按它参与标题比例推断。</summary>
    private const double BaseFontSize = 16;

    private static readonly HashSet<string> VoidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "br", "hr", "img", "input", "meta", "link", "area", "base", "col", "embed", "source", "track", "wbr",
    };

    /// <summary>开始标签之后要整块跳过内容的元素（映射到对应的结束标签前缀）。</summary>
    private static readonly Dictionary<string, string> SkipUntilClosingTag = new(StringComparer.OrdinalIgnoreCase)
    {
        ["script"] = "</script",
        ["style"] = "</style",
        ["head"] = "</head",
        ["title"] = "</title",
    };

    public static FlowDocument? Parse(string? html)
    {
        if (html is null || html.Length == 0)
        {
            return null;
        }

        try
        {
            Uri? sourceUri = null;
            foreach (var line in html.Split('\n'))
            {
                if (line.StartsWith("SourceURL:", StringComparison.OrdinalIgnoreCase))
                {
                    Uri.TryCreate(line[10..].Trim(), UriKind.Absolute, out sourceUri);
                    break;
                }
            }
            return Build(ExtractFragment(html), sourceUri);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// Windows 剪贴板的 "HTML Format" 带有几行头信息（Version / StartHTML / …），
    /// 正文在 StartFragment / EndFragment 之间；没有标记时跳过头信息行。
    /// </summary>
    internal static string ExtractFragment(string html)
    {
        const string startMarker = "<!--StartFragment-->";
        const string endMarker = "<!--EndFragment-->";
        var start = html.IndexOf(startMarker, StringComparison.OrdinalIgnoreCase);
        if (start >= 0)
        {
            start += startMarker.Length;
            var end = html.IndexOf(endMarker, start, StringComparison.OrdinalIgnoreCase);
            return end >= 0 ? html[start..end] : html[start..];
        }

        if (!html.StartsWith("Version:", StringComparison.OrdinalIgnoreCase))
        {
            return html;
        }

        var lineStart = 0;
        while (lineStart < html.Length)
        {
            var lineEnd = html.IndexOf('\n', lineStart);
            if (lineEnd < 0)
            {
                lineEnd = html.Length;
            }
            var line = html[lineStart..lineEnd].Trim();
            if (line.Length == 0 || line[0] == '<' || !IsHeaderLine(line))
            {
                return html[lineStart..];
            }
            lineStart = lineEnd + 1;
        }
        return string.Empty;
    }

    private static bool IsHeaderLine(string line)
    {
        var separator = line.IndexOf(':');
        if (separator <= 0)
        {
            return false;
        }
        foreach (var character in line[..separator])
        {
            if (!(char.IsLetter(character) || character == '-'))
            {
                return false;
            }
        }
        return true;
    }

    private static FlowDocument Build(string markup, Uri? sourceUri)
    {
        var builder = new Builder(sourceUri);
        var index = 0;
        while (index < markup.Length)
        {
            if (markup[index] != '<')
            {
                var nextTag = markup.IndexOf('<', index);
                if (nextTag < 0)
                {
                    nextTag = markup.Length;
                }
                builder.AppendText(WebUtility.HtmlDecode(markup[index..nextTag]));
                index = nextTag;
                continue;
            }

            if (markup.AsSpan(index).StartsWith("<!--", StringComparison.Ordinal))
            {
                var commentEnd = markup.IndexOf("-->", index, StringComparison.Ordinal);
                index = commentEnd < 0 ? markup.Length : commentEnd + 3;
                continue;
            }
            if (markup.AsSpan(index).StartsWith("<!", StringComparison.Ordinal) ||
                markup.AsSpan(index).StartsWith("<?", StringComparison.Ordinal))
            {
                var declarationEnd = markup.IndexOf('>', index);
                index = declarationEnd < 0 ? markup.Length : declarationEnd + 1;
                continue;
            }

            var tagEnd = markup.IndexOf('>', index);
            if (tagEnd < 0)
            {
                builder.AppendText(WebUtility.HtmlDecode(markup[(index + 1)..]));
                break;
            }

            var inner = markup[(index + 1)..tagEnd];
            index = tagEnd + 1;
            var isClosing = inner.StartsWith("/", StringComparison.Ordinal);
            if (isClosing)
            {
                inner = inner[1..];
            }
            var selfClosing = inner.EndsWith("/", StringComparison.Ordinal);
            if (selfClosing)
            {
                inner = inner[..^1];
            }

            var nameLength = 0;
            while (nameLength < inner.Length && (char.IsLetterOrDigit(inner[nameLength]) || inner[nameLength] == '-'))
            {
                nameLength++;
            }
            var name = inner[..nameLength].ToLowerInvariant();
            if (name.Length == 0)
            {
                continue;
            }
            var attributes = ParseAttributes(inner[nameLength..]);

            // Documentation sites often append a heading permalink that appears in copied text.
            if (!isClosing && name == "a" &&
                attributes.TryGetValue("class", out var className) &&
                className.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Any(value =>
                    value.Equals("hash-link", StringComparison.OrdinalIgnoreCase)))
            {
                var end = markup.IndexOf("</a", index, StringComparison.OrdinalIgnoreCase);
                var endTag = end < 0 ? -1 : markup.IndexOf('>', end);
                index = endTag < 0 ? markup.Length : endTag + 1;
                continue;
            }

            if (isClosing)
            {
                builder.CloseTag(name);
                continue;
            }

            builder.OpenTag(name, attributes);
            if (selfClosing || VoidElements.Contains(name))
            {
                builder.CloseTag(name);
                continue;
            }
            if (SkipUntilClosingTag.TryGetValue(name, out var closingTag))
            {
                var skipEnd = markup.IndexOf(closingTag, index, StringComparison.OrdinalIgnoreCase);
                index = skipEnd < 0 ? markup.Length : skipEnd;
            }
        }
        return builder.Finish();
    }

    private static Dictionary<string, string> ParseAttributes(string source)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        while (index < source.Length)
        {
            while (index < source.Length && (char.IsWhiteSpace(source[index]) || source[index] == '/'))
            {
                index++;
            }
            if (index >= source.Length)
            {
                break;
            }

            var nameStart = index;
            while (index < source.Length && !char.IsWhiteSpace(source[index]) && source[index] != '=')
            {
                index++;
            }
            var name = source[nameStart..index].ToLowerInvariant();
            while (index < source.Length && char.IsWhiteSpace(source[index]))
            {
                index++;
            }

            var value = string.Empty;
            if (index < source.Length && source[index] == '=')
            {
                index++;
                while (index < source.Length && char.IsWhiteSpace(source[index]))
                {
                    index++;
                }
                if (index < source.Length && (source[index] == '"' || source[index] == '\''))
                {
                    var quote = source[index++];
                    var valueStart = index;
                    while (index < source.Length && source[index] != quote)
                    {
                        index++;
                    }
                    value = WebUtility.HtmlDecode(source[valueStart..index]);
                    if (index < source.Length)
                    {
                        index++;
                    }
                }
                else
                {
                    var valueStart = index;
                    while (index < source.Length && !char.IsWhiteSpace(source[index]))
                    {
                        index++;
                    }
                    value = WebUtility.HtmlDecode(source[valueStart..index]);
                }
            }

            if (name.Length > 0)
            {
                attributes[name] = value;
            }
        }
        return attributes;
    }

    private readonly record struct InlineStyle(
        string? Link,
        bool Bold,
        bool Italic,
        bool Strike,
        bool Mono,
        double FontSize,
        string? FontFamily)
    {
        public static readonly InlineStyle Body = new(null, false, false, false, false, BaseFontSize, null);
    }

    private sealed class Builder
    {
        private readonly Uri? sourceUri;

        public Builder(Uri? sourceUri)
        {
            this.sourceUri = sourceUri;
        }
        private static readonly HashSet<string> BlockElements = new(StringComparer.OrdinalIgnoreCase)
        {
            "p", "div", "section", "article", "header", "footer", "main", "aside", "nav", "blockquote",
            "table", "tbody", "thead", "tfoot", "tr", "dt", "dd", "figure", "figcaption", "address", "hr",
        };

        private static readonly HashSet<string> BoldElements = new(StringComparer.OrdinalIgnoreCase) { "b", "strong" };

        private static readonly HashSet<string> ItalicElements =
            new(StringComparer.OrdinalIgnoreCase) { "i", "em", "cite", "var", "dfn" };

        private static readonly HashSet<string> StrikeElements =
            new(StringComparer.OrdinalIgnoreCase) { "s", "strike", "del" };

        private static readonly HashSet<string> MonoElements =
            new(StringComparer.OrdinalIgnoreCase) { "code", "kbd", "samp", "tt" };

        private static readonly HashSet<string> StyledElements = new(StringComparer.OrdinalIgnoreCase)
        {
            "span", "sub", "sup", "mark", "small", "big", "label", "abbr", "time", "q", "ins",
        };

        private readonly FlowDocument document = new() { PagePadding = new Thickness(0), FontSize = BaseFontSize };
        private readonly Stack<InlineStyle> inlineStack = new();
        private readonly Stack<List> lists = new();
        private readonly StringBuilder pendingText = new();
        private InlineStyle style = InlineStyle.Body;
        private Paragraph? paragraph;
        private ListItem? listItem;
        private bool preformatted;
        private bool needsSpace;
        private bool suppressLeadingWhitespace = true;

        public FlowDocument Finish()
        {
            CloseBlock();
            FinalizeListItem();
            while (lists.Count > 0)
            {
                AddBlock(lists.Pop());
            }
            return document;
        }

        public void OpenTag(string name, Dictionary<string, string> attributes)
        {
            if (name.Length == 2 && name[0] == 'h' && name[1] is >= '1' and <= '6')
            {
                CloseBlock();
                PushStyle(HeadingStyle(name[1] - '0'));
                StartParagraph();
            }
            else if (BlockElements.Contains(name))
            {
                CloseBlock();
            }
            else if (name == "pre")
            {
                CloseBlock();
                PushStyle(style with { Mono = true });
                preformatted = true;
                StartParagraph();
            }
            else if (name is "ul" or "ol")
            {
                CloseBlock();
                lists.Push(new List
                {
                    MarkerStyle = name == "ol" ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                    MarkerOffset = 18,
                    Padding = new Thickness(18, 0, 0, 0),
                });
            }
            else if (name == "li")
            {
                FinalizeListItem();
                listItem = new ListItem();
                StartParagraph();
            }
            else if (name == "br")
            {
                FlushText();
                EnsureParagraph();
                paragraph!.Inlines.Add(new LineBreak());
                suppressLeadingWhitespace = true;
                needsSpace = false;
            }
            else if (BoldElements.Contains(name))
            {
                PushStyle(style with { Bold = true });
            }
            else if (ItalicElements.Contains(name))
            {
                PushStyle(style with { Italic = true });
            }
            else if (StrikeElements.Contains(name))
            {
                PushStyle(style with { Strike = true });
            }
            else if (MonoElements.Contains(name))
            {
                PushStyle(style with { Mono = true });
            }
            else if (name == "a")
            {
                if (attributes.TryGetValue("href", out var href) && href.Length > 0)
                {
                    if (sourceUri is not null && Uri.TryCreate(sourceUri, href, out var absoluteUri))
                    {
                        href = absoluteUri.AbsoluteUri;
                    }
                    PushStyle(style with { Link = href });
                }
                else
                {
                    PushStyle(style);
                }
            }
            else if (name == "font")
            {
                PushStyle(ApplyFontAttributes(style, attributes));
            }
            else if (StyledElements.Contains(name))
            {
                PushStyle(ApplyStyleAttribute(style, attributes.GetValueOrDefault("style"), name));
            }
        }

        public void CloseTag(string name)
        {
            if (name.Length == 2 && name[0] == 'h' && name[1] is >= '1' and <= '6')
            {
                CloseBlock();
                PopStyle();
            }
            else if (BlockElements.Contains(name))
            {
                CloseBlock();
            }
            else if (name == "pre")
            {
                CloseBlock();
                preformatted = false;
                PopStyle();
            }
            else if (name is "ul" or "ol")
            {
                CloseBlock();
                FinalizeListItem();
                if (lists.Count > 0)
                {
                    var list = lists.Pop();
                    if (list.ListItems.Count > 0)
                    {
                        AddBlock(list);
                    }
                }
            }
            else if (name == "li")
            {
                CloseBlock();
                FinalizeListItem();
            }
            else if (BoldElements.Contains(name) || ItalicElements.Contains(name) || StrikeElements.Contains(name) ||
                     MonoElements.Contains(name) || StyledElements.Contains(name) || name is "a" or "font")
            {
                PopStyle();
            }
        }

        public void AppendText(string decoded)
        {
            if (decoded.Length == 0)
            {
                return;
            }

            if (preformatted)
            {
                foreach (var character in decoded)
                {
                    if (character == '\n')
                    {
                        FlushText();
                        EnsureParagraph();
                        paragraph!.Inlines.Add(new LineBreak());
                    }
                    else if (character != '\r')
                    {
                        pendingText.Append(character);
                    }
                }
                return;
            }

            // 普通文本里连续空白折叠成一个空格；块首、换行后的空白丢弃；
            // 空格在下一段文字真正出现时才补上，所以行尾不会残留空格。
            foreach (var character in decoded)
            {
                if (char.IsWhiteSpace(character))
                {
                    if (!suppressLeadingWhitespace)
                    {
                        needsSpace = true;
                    }
                }
                else
                {
                    EnsureParagraph();
                    if (needsSpace && HasContent())
                    {
                        pendingText.Append(' ');
                    }
                    needsSpace = false;
                    suppressLeadingWhitespace = false;
                    pendingText.Append(character);
                }
            }
        }

        private bool HasContent() => pendingText.Length > 0 || paragraph is { Inlines.Count: > 0 };

        private void PushStyle(InlineStyle next)
        {
            FlushText();
            inlineStack.Push(style);
            style = next;
        }

        private void PopStyle()
        {
            FlushText();
            if (inlineStack.Count > 0)
            {
                style = inlineStack.Pop();
            }
        }

        private void StartParagraph()
        {
            paragraph = new Paragraph { Margin = new Thickness(0) };
            suppressLeadingWhitespace = true;
            needsSpace = false;
        }

        private void EnsureParagraph()
        {
            if (paragraph is null)
            {
                StartParagraph();
            }
        }

        private void FlushText()
        {
            if (pendingText.Length == 0)
            {
                return;
            }
            EnsureParagraph();

            var run = new Run(pendingText.ToString());
            pendingText.Clear();
            if (style.FontSize != BaseFontSize)
            {
                run.FontSize = style.FontSize;
            }
            if (style.Bold)
            {
                run.FontWeight = FontWeights.Bold;
            }
            if (style.Italic)
            {
                run.FontStyle = FontStyles.Italic;
            }
            if (style.Mono)
            {
                run.FontFamily = new FontFamily("Consolas");
            }
            else if (style.FontFamily is not null)
            {
                run.FontFamily = new FontFamily(style.FontFamily);
            }
            if (style.Strike)
            {
                run.TextDecorations = TextDecorations.Strikethrough;
            }

            if (style.Link is string link && Uri.TryCreate(link, UriKind.RelativeOrAbsolute, out var uri))
            {
                paragraph!.Inlines.Add(new Hyperlink(run) { NavigateUri = uri });
            }
            else
            {
                paragraph!.Inlines.Add(run);
            }
        }

        private void CloseBlock()
        {
            FlushText();
            if (paragraph is { Inlines.Count: > 0 } finished)
            {
                AddBlock(finished);
            }
            paragraph = null;
        }

        private void FinalizeListItem()
        {
            if (listItem is null)
            {
                return;
            }
            if (listItem.Blocks.Count == 0)
            {
                listItem.Blocks.Add(new Paragraph());
            }
            if (lists.Count > 0)
            {
                lists.Peek().ListItems.Add(listItem);
            }
            else
            {
                // 孤立的 <li>（不在 <ul>/<ol> 里）：直接把内容当作普通块插入。
                foreach (var block in listItem.Blocks.ToList())
                {
                    document.Blocks.Add(block);
                }
            }
            listItem = null;
        }

        /// <summary>列表项里的内容归到当前列表项，其余内容直接进文档。</summary>
        private void AddBlock(Block block)
        {
            if (listItem is not null)
            {
                listItem.Blocks.Add(block);
            }
            else
            {
                document.Blocks.Add(block);
            }
        }

        private static InlineStyle HeadingStyle(int level)
        {
            var scale = level switch
            {
                1 => 2.0,
                2 => 1.5,
                3 => 1.17,
                4 => 1.0,
                5 => 0.83,
                _ => 0.67,
            };
            return InlineStyle.Body with { Bold = true, FontSize = Math.Round(BaseFontSize * scale) };
        }

        private static InlineStyle ApplyFontAttributes(InlineStyle current, Dictionary<string, string> attributes)
        {
            var next = current;
            if (attributes.TryGetValue("face", out var face) && face.Length > 0)
            {
                var family = face.Split(',')[0].Trim().Trim('"');
                next = next with { FontFamily = family, Mono = next.Mono || IsMonospaceFamily(family) };
            }
            if (attributes.TryGetValue("size", out var sizeText) && int.TryParse(sizeText, out var size))
            {
                var pixels = size switch
                {
                    <= 1 => 10.0,
                    2 => 13.0,
                    3 => 16.0,
                    4 => 18.0,
                    5 => 24.0,
                    6 => 32.0,
                    _ => 48.0,
                };
                next = next with { FontSize = pixels };
            }
            return next;
        }

        private static InlineStyle ApplyStyleAttribute(InlineStyle current, string? styleAttribute, string tagName)
        {
            var next = tagName switch
            {
                "big" => current with { FontSize = 20 },
                "small" => current with { FontSize = 13 },
                _ => current,
            };
            if (styleAttribute is null || styleAttribute.Length == 0)
            {
                return next;
            }

            foreach (var rawDeclaration in styleAttribute.Split(';'))
            {
                var separator = rawDeclaration.IndexOf(':');
                if (separator < 0)
                {
                    continue;
                }
                var property = rawDeclaration[..separator].Trim().ToLowerInvariant();
                var value = rawDeclaration[(separator + 1)..].Trim();
                switch (property)
                {
                    case "font-weight":
                        if (value.Equals("bold", StringComparison.OrdinalIgnoreCase) ||
                            value.Equals("bolder", StringComparison.OrdinalIgnoreCase) ||
                            (int.TryParse(value, out var weight) && weight >= 600))
                        {
                            next = next with { Bold = true };
                        }
                        break;
                    case "font-style" when value.Equals("italic", StringComparison.OrdinalIgnoreCase) ||
                                          value.Equals("oblique", StringComparison.OrdinalIgnoreCase):
                        next = next with { Italic = true };
                        break;
                    case "text-decoration" when value.Contains("line-through", StringComparison.OrdinalIgnoreCase):
                        next = next with { Strike = true };
                        break;
                    case "font-family" when value.Length > 0 && IsMonospaceFamily(value.Split(',')[0].Trim().Trim('"')):
                        next = next with { Mono = true };
                        break;
                    case "font-size" when TryParseFontSize(value, out var pixels):
                        next = next with { FontSize = pixels };
                        break;
                }
            }
            return next;
        }

        private static bool IsMonospaceFamily(string family) =>
            family.Contains("mono", StringComparison.OrdinalIgnoreCase) ||
            family.Contains("courier", StringComparison.OrdinalIgnoreCase) ||
            family.Contains("consolas", StringComparison.OrdinalIgnoreCase) ||
            family.Contains("console", StringComparison.OrdinalIgnoreCase);

        private static bool TryParseFontSize(string value, out double pixels)
        {
            const NumberStyles NumberStyle = NumberStyles.Float;
            pixels = BaseFontSize;

            if (value.EndsWith("px", StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(value[..^2], NumberStyle, CultureInfo.InvariantCulture, out var px))
            {
                pixels = px;
                return true;
            }
            if ((value.EndsWith("em", StringComparison.OrdinalIgnoreCase) || value.EndsWith("rem", StringComparison.OrdinalIgnoreCase)) &&
                double.TryParse(value[..^2], NumberStyle, CultureInfo.InvariantCulture, out var em))
            {
                pixels = em * BaseFontSize;
                return true;
            }
            if (value.EndsWith("%", StringComparison.Ordinal) &&
                double.TryParse(value[..^1], NumberStyle, CultureInfo.InvariantCulture, out var percent))
            {
                pixels = percent * BaseFontSize / 100;
                return true;
            }
            if (value.EndsWith("pt", StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(value[..^2], NumberStyle, CultureInfo.InvariantCulture, out var points))
            {
                pixels = points * BaseFontSize / 12;
                return true;
            }

            var keywordSize = value.ToLowerInvariant() switch
            {
                "xx-small" => 9.0,
                "x-small" => 10.0,
                "small" => 13.0,
                "medium" => 16.0,
                "large" => 18.0,
                "x-large" => 24.0,
                "xx-large" => 32.0,
                _ => -1.0,
            };
            if (keywordSize < 0)
            {
                return false;
            }
            pixels = keywordSize;
            return true;
        }
    }
}
