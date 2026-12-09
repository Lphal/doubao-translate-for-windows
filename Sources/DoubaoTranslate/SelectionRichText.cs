using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace DoubaoTranslate;

/// <summary>富文本片段及其有效样式（字号、粗体等均为继承后的实际值）。</summary>
internal sealed record RichRun(
    string Text,
    double FontSize,
    bool Bold,
    bool Italic,
    bool Monospaced,
    string? LinkURL);

/// <summary>
/// 一个段落。Mac 版按 "\n" 切分段落，这里把段落里的软换行（LineBreak）同样视为段落边界。
/// </summary>
internal sealed record RichParagraph(List<RichRun> Runs, bool InList, bool Ordered)
{
    public string Text => string.Concat(Runs.Select(run => run.Text));
}

/// <summary>
/// 富文本（输入框文档、剪贴板里的 RTF / HTML）转 Markdown，对应 Mac 版 SelectionRichText.swift。
/// 富文本来源与选区文字对不上时返回 null，避免把不相关的格式带进翻译请求。
/// </summary>
public static class SelectionRichText
{
    private static readonly Regex ZeroWidthPattern = new(@"[\u200B-\u200D\uFEFF]", RegexOptions.Compiled);

    private static readonly Regex WhitespacePattern = new(@"\s+", RegexOptions.Compiled);

    private static readonly HashSet<string> MonospaceFontFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        "Consolas",
        "Courier New",
        "Courier",
        "Cascadia Mono",
        "Cascadia Code",
        "Lucida Console",
        "Monaco",
        "Menlo",
        "SF Mono",
        "Source Code Pro",
        "Fira Code",
        "Fira Mono",
        "JetBrains Mono",
        "Ubuntu Mono",
        "DejaVu Sans Mono",
        "Global Monospace",
    };

    /// <summary>输入框里的富文本 → Markdown（对应 AutoHeightTextEditor 的 textDidChange）。</summary>
    public static string? MarkdownFromDocument(FlowDocument document, string selectedText)
    {
        var paragraphs = RichTextWalker.Walk(document);
        var source = string.Join("\n", paragraphs.Select(paragraph => paragraph.Text));
        if (!MatchesSelection(source, selectedText))
        {
            return null;
        }
        return AttributedTextMarkdown.Convert(paragraphs);
    }

    /// <summary>剪贴板富文本 → Markdown，优先使用保留网页结构的 HTML。</summary>
    public static string? MarkdownFromRichText(string? rtf, string? html, string selectedText)
    {
        var document = HtmlRichText.Parse(html);
        if (document is not null && MarkdownFromDocument(document, selectedText) is { } markdown)
        {
            return markdown;
        }
        document = FromRTF(rtf);
        return document is null ? null : MarkdownFromDocument(document, selectedText);
    }

    /// <summary>
    /// 富文本和纯文本对空白、换行、标题分隔符的处理可能不同。
    /// 先按可见文字内容比对，避免多段选区因此被误判为“不是同一段文本”。
    /// </summary>
    public static bool MatchesSelection(string lhs, string rhs)
    {
        var normalizedLHS = NormalizeWhitespace(lhs);
        var normalizedRHS = NormalizeWhitespace(rhs);
        if (normalizedLHS == normalizedRHS)
        {
            return true;
        }

        var contentLHS = VisibleContent(normalizedLHS);
        var contentRHS = VisibleContent(normalizedRHS);
        return contentLHS.Length > 0 && contentLHS == contentRHS;
    }

    public static FlowDocument? FromRTF(string? rtf)
    {
        if (string.IsNullOrEmpty(rtf))
        {
            return null;
        }

        // RTF 的默认字号是 12pt（16px），未显式指定字号的片段按它参与标题比例推断。
        var document = new FlowDocument { PagePadding = new Thickness(0), FontSize = 16 };
        var range = new TextRange(document.ContentStart, document.ContentEnd);
        try
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(rtf));
            // 格式不合法时 Load 会抛异常，见下面的 catch。
            range.Load(stream, DataFormats.Rtf);
            if (document.Blocks.Count == 0)
            {
                return null;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // 第三方程序写入的 RTF 可能不合法，忽略即可。
            return null;
        }
        return document;
    }

    internal static bool IsMonospaced(FontFamily? family)
    {
        if (family is null)
        {
            return false;
        }
        foreach (var name in family.FamilyNames.Values)
        {
            if (MonospaceFontFamilies.Contains(name))
            {
                return true;
            }
        }
        return MonospaceFontFamilies.Contains(family.Source);
    }

    private static string NormalizeWhitespace(string text) =>
        WhitespacePattern.Replace(ZeroWidthPattern.Replace(text, string.Empty).Replace("#", " "), " ").Trim();

    private static string VisibleContent(string text)
    {
        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsLetterOrDigit(text, i))
            {
                builder.Append(text[i]);
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) builder.Append(text[++i]);
            }
            else if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) i++;
        }
        return builder.ToString();
    }
}

internal static class RichTextWalker
{
    private sealed record ListState(bool Ordered);

    private sealed class WalkContext
    {
        private readonly List<RichParagraph> paragraphs = new();
        private List<RichRun>? current;
        private ListState? currentList;

        public List<RichParagraph> Paragraphs => paragraphs;

        public void Finish() => Flush();

        public void BeginParagraph(ListState? list)
        {
            Flush();
            current = new List<RichRun>();
            currentList = list;
        }

        public void BreakLine()
        {
            Flush();
            current = new List<RichRun>();
        }

        public void AddRun(RichRun run)
        {
            current ??= new List<RichRun>();
            current.Add(run);
        }

        private void Flush()
        {
            if (current is { Count: > 0 } runs)
            {
                paragraphs.Add(new RichParagraph(runs, currentList is not null, currentList?.Ordered ?? false));
            }
            current = null;
        }
    }

    public static List<RichParagraph> Walk(FlowDocument document)
    {
        var context = new WalkContext();
        WalkBlocks(document.Blocks, list: null, context);
        context.Finish();
        return context.Paragraphs;
    }

    private static void WalkBlocks(BlockCollection blocks, ListState? list, WalkContext context)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Paragraph paragraph:
                    context.BeginParagraph(list);
                    foreach (var inline in paragraph.Inlines)
                    {
                        WalkInline(inline, link: null, context);
                    }
                    break;
                case List listBlock:
                    var state = new ListState(IsOrderedList(listBlock.MarkerStyle));
                    foreach (var item in listBlock.ListItems)
                    {
                        WalkBlocks(item.Blocks, state, context);
                    }
                    break;
                case Section section:
                    WalkBlocks(section.Blocks, list, context);
                    break;
                case Table table:
                    foreach (var rowGroup in table.RowGroups)
                    {
                        foreach (var row in rowGroup.Rows)
                        {
                            foreach (var cell in row.Cells)
                            {
                                WalkBlocks(cell.Blocks, list, context);
                            }
                        }
                    }
                    break;
            }
        }
    }

    private static bool IsOrderedList(TextMarkerStyle style) => style is TextMarkerStyle.Decimal
        or TextMarkerStyle.LowerLatin
        or TextMarkerStyle.UpperLatin
        or TextMarkerStyle.LowerRoman
        or TextMarkerStyle.UpperRoman;

    private static void WalkInline(Inline inline, string? link, WalkContext context)
    {
        switch (inline)
        {
            case Run run:
                var text = run.Text ?? string.Empty;
                var segments = text.Split('\n');
                for (var index = 0; index < segments.Length; index++)
                {
                    if (index > 0)
                    {
                        context.BreakLine();
                    }
                    var segment = segments[index].TrimEnd('\r');
                    if (segment.Length > 0)
                    {
                        context.AddRun(new RichRun(
                            segment,
                            run.FontSize,
                            run.FontWeight >= FontWeights.SemiBold,
                            run.FontStyle == FontStyles.Italic,
                            SelectionRichText.IsMonospaced(run.FontFamily),
                            link));
                    }
                }
                break;
            case LineBreak:
                context.BreakLine();
                break;
            case Hyperlink hyperlink:
                var address = hyperlink.NavigateUri?.ToString() ?? link;
                foreach (var child in hyperlink.Inlines)
                {
                    WalkInline(child, address, context);
                }
                break;
            case Span span:
                foreach (var child in span.Inlines)
                {
                    WalkInline(child, link, context);
                }
                break;
        }
    }
}

/// <summary>富文本 → Markdown 的转换规则，对应 Mac 版的 AttributedTextMarkdown。</summary>
internal static class AttributedTextMarkdown
{
    private readonly record struct RunFlags(bool Bold, bool Italic, bool Monospaced, string? LinkURL);

    public static string? Convert(List<RichParagraph> paragraphs)
    {
        var bodyFontSize = InferredBodyFontSize(paragraphs);
        var parts = new List<string>();
        var hasFormatting = false;
        var paragraphCount = 0;

        foreach (var paragraph in paragraphs)
        {
            var text = paragraph.Text;
            if (text.Length == 0)
            {
                continue;
            }

            paragraphCount++;
            var leadingIndex = FirstNonWhitespaceIndex(text);
            if (leadingIndex < 0)
            {
                continue;
            }

            var rendered = RenderParagraph(paragraph, RunAtIndex(paragraph, leadingIndex), bodyFontSize);
            if (rendered.Text.Length == 0)
            {
                continue;
            }
            parts.Add(rendered.Text);
            hasFormatting |= rendered.HasFormatting;
        }

        if (parts.Count == 0)
        {
            return null;
        }
        // 只有一段且没有任何格式时当作普通文本，避免把普通输入当成 Markdown 发给翻译服务。
        if (!hasFormatting && paragraphCount <= 1)
        {
            return null;
        }
        return string.Join("\n\n", parts);
    }

    private static (string Text, bool HasFormatting) RenderParagraph(
        RichParagraph paragraph,
        RichRun leading,
        double bodyFontSize)
    {
        var level = HeadingLevel(leading.FontSize, bodyFontSize, leading.Bold);
        if (level > 0)
        {
            var heading = RenderInlineAttributes(paragraph);
            return (new string('#', level) + " " + heading.Text, true);
        }

        if (paragraph.InList)
        {
            var item = RenderInlineAttributes(paragraph);
            return ((paragraph.Ordered ? "1. " : "- ") + item.Text, true);
        }

        return RenderInlineAttributes(paragraph);
    }

    private static (string Text, bool HasFormatting) RenderInlineAttributes(RichParagraph paragraph)
    {
        var parts = new List<string>();
        var hasFormatting = false;
        var buffer = new StringBuilder();
        RunFlags? pending = null;

        void Flush()
        {
            if (pending is not { } flags)
            {
                return;
            }
            var raw = buffer.ToString();
            buffer.Clear();
            pending = null;
            if (raw.Length == 0)
            {
                return;
            }

            var content = raw.Trim();
            if (content.Length == 0)
            {
                parts.Add(raw);
                return;
            }
            var contentStart = raw.IndexOf(content, StringComparison.Ordinal);

            hasFormatting |= flags.Bold || flags.Italic || flags.Monospaced || flags.LinkURL is not null;
            var text = flags.Monospaced ? InlineCode(content) : EscapeMarkdown(content);
            if (flags.LinkURL is not null)
            {
                text = LinkText(text, flags.LinkURL);
            }
            if (flags.Italic && flags.Bold)
            {
                text = $"***{text}***";
            }
            else if (flags.Bold)
            {
                text = $"**{text}**";
            }
            else if (flags.Italic)
            {
                text = $"*{text}*";
            }
            parts.Add(raw[..contentStart] + text + raw[(contentStart + content.Length)..]);
        }

        foreach (var run in paragraph.Runs)
        {
            var flags = new RunFlags(run.Bold, run.Italic, run.Monospaced, run.LinkURL);
            if (pending is { } current && current != flags)
            {
                Flush();
            }
            pending = flags;
            buffer.Append(run.Text);
        }
        Flush();

        return (string.Join(string.Empty, parts), hasFormatting);
    }

    /// <summary>按可见字符数推断正文字号：出现最多的字号即正文，并列时取较小者。</summary>
    private static double InferredBodyFontSize(List<RichParagraph> paragraphs)
    {
        var weights = new Dictionary<int, int>();
        foreach (var run in paragraphs.SelectMany(paragraph => paragraph.Runs))
        {
            var visibleCount = run.Text.Count(character => !char.IsWhiteSpace(character));
            if (visibleCount == 0)
            {
                continue;
            }
            var size = (int)Math.Round(run.FontSize, MidpointRounding.AwayFromZero);
            weights[size] = weights.GetValueOrDefault(size) + visibleCount;
        }

        var dominantSize = 13;
        var dominantCount = -1;
        foreach (var pair in weights.OrderBy(pair => pair.Key))
        {
            if (pair.Value > dominantCount)
            {
                dominantCount = pair.Value;
                dominantSize = pair.Key;
            }
        }
        return dominantSize;
    }

    private static int HeadingLevel(double fontSize, double bodyFontSize, bool isBold)
    {
        var ratio = bodyFontSize > 0 ? fontSize / bodyFontSize : 1;
        if (ratio >= 1.34)
        {
            return 1;
        }
        if (ratio >= 1.18)
        {
            return 2;
        }
        if (ratio >= 1.08 && isBold)
        {
            return 3;
        }
        return 0;
    }

    private static RichRun RunAtIndex(RichParagraph paragraph, int index)
    {
        var offset = 0;
        foreach (var run in paragraph.Runs)
        {
            if (index < offset + run.Text.Length)
            {
                return run;
            }
            offset += run.Text.Length;
        }
        return paragraph.Runs[^1];
    }

    private static int FirstNonWhitespaceIndex(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            if (!char.IsWhiteSpace(text[index]))
            {
                return index;
            }
        }
        return -1;
    }

    private static string EscapeMarkdown(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (character is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>')
            {
                escaped.Append('\\');
            }
            escaped.Append(character);
        }
        return escaped.ToString().Replace("\n", "  \n");
    }

    private static string InlineCode(string text)
    {
        var longestRun = 0;
        var current = 0;
        foreach (var character in text)
        {
            current = character == '`' ? current + 1 : 0;
            longestRun = Math.Max(longestRun, current);
        }
        var fence = new string('`', longestRun + 1);
        return fence + text + fence;
    }

    private static string LinkText(string text, string url)
    {
        var destination = url.Replace(")", "\\)");
        return $"[{text}]({destination})";
    }
}
