using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Navigation;
using System.Windows.Media;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MdBlock = Markdig.Syntax.Block;
using MdInline = Markdig.Syntax.Inlines.Inline;

namespace DoubaoTranslate;

public sealed record RenderedDocument(FlowDocument Document, string Text);

/// <summary>
/// 把译文 Markdown 渲染成可显示的富文本（对应 Mac 版 MarkdownTextRenderer.swift，
/// 原实现基于 AttributedString(markdown:)）。字号缩放、段距与缩进沿用 Mac 版的取值。
/// </summary>
public static class MarkdownTextRenderer
{
    private enum BlockKind
    {
        Paragraph,
        Heading,
        UnorderedList,
        OrderedList,
        BlockQuote,
        CodeBlock,
    }

    /// <summary>一个待渲染的块；对应 Mac 版里一段具有相同 PresentationIntent 的文本。</summary>
    private sealed record BlockItem(
        BlockKind Kind,
        int Level,
        int Ordinal,
        LeafBlock? Leaf,
        CodeBlock? Code,
        string RawText);

    private readonly record struct InlineStyle(bool Bold, bool Italic, bool IsCode, bool Strikethrough, string? LinkURL);

    private readonly record struct ListContext(bool IsOrdered, int Ordinal);

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
        .Build();

    private static readonly Regex ListPrefixPattern = new(
        @"^\s*(?:[•│]|\d+\.)\s+",
        RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly FontFamily CodeFontFamily = new("Consolas");

    public const double DefaultFontSize = 15;

    public static FlowDocument? ToFlowDocument(string markdown, double fontSize) =>
        Render(markdown, fontSize)?.Document;

    /// <summary>去掉列表符号和引用竖线后的纯文本，用于复制和朗读。</summary>
    public static string PlainText(string markdown, double fontSize = DefaultFontSize)
    {
        var rendered = Render(markdown, fontSize);
        if (rendered is null)
        {
            return markdown.Trim();
        }

        var lines = rendered.Text.Split('\n').Select(line => ListPrefixPattern.Replace(line, string.Empty));
        return string.Join("\n", lines).Trim();
    }

    public static RenderedDocument? Render(string? markdown, double fontSize)
    {
        if (markdown is null || markdown.Length == 0)
        {
            return null;
        }

        MarkdownDocument parsed;
        try
        {
            parsed = Markdown.Parse(markdown, Pipeline);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return null;
        }

        var items = new List<BlockItem>();
        Collect(parsed, inQuote: false, list: null, items);

        var document = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontFamily = SystemFonts.MessageFontFamily,
            FontSize = fontSize,
        };
        var text = new StringBuilder();
        foreach (var item in items)
        {
            var style = new BlockStyle(item.Kind, item.Level, item.Ordinal, fontSize);
            var paragraph = new Paragraph();
            ApplyParagraphStyle(paragraph, style);

            var body = item.Code is not null
                ? AppendCodeBlock(paragraph, item.Code, style)
                : item.RawText.Length > 0
                    ? AppendPlainLines(paragraph, item.RawText, style)
                    : AppendInlines(paragraph, item.Leaf?.Inline, style);
            if (body.Length == 0)
            {
                continue;
            }

            if (text.Length > 0)
            {
                text.Append('\n');
            }
            if (item.Kind == BlockKind.Heading)
            {
                var markers = new string('#', item.Level) + " ";
                paragraph.Inlines.InsertBefore(paragraph.Inlines.FirstInline, new Run(markers));
                text.Append(markers);
            }
            if (style.Prefix.Length > 0)
            {
                paragraph.Inlines.InsertBefore(paragraph.Inlines.FirstInline, CreatePrefix(style));
                text.Append(style.Prefix);
            }
            text.Append(body);
            document.Blocks.Add(paragraph);
        }

        return document.Blocks.Count > 0 ? new RenderedDocument(document, text.ToString()) : null;
    }

    private static void Collect(MdBlock block, bool inQuote, ListContext? list, List<BlockItem> items)
    {
        switch (block)
        {
            case HeadingBlock heading:
                items.Add(new BlockItem(BlockKind.Heading, heading.Level, 0, heading, null, string.Empty));
                break;
            case CodeBlock code:
                items.Add(new BlockItem(BlockKind.CodeBlock, 0, 0, null, code, string.Empty));
                break;
            case HtmlBlock html:
                // 与 Mac 版一致：行内 HTML 不解析，按原始文字显示。
                items.Add(new BlockItem(BlockKind.Paragraph, 0, 0, null, null, html.Lines.ToString()));
                break;
            case ParagraphBlock paragraph:
                items.Add(new BlockItem(KindFor(inQuote, list), 0, list?.Ordinal ?? 0, paragraph, null, string.Empty));
                break;
            case QuoteBlock quote:
                foreach (var child in quote)
                {
                    Collect(child, inQuote: true, list, items);
                }
                break;
            case ListBlock listBlock:
                var ordinal = int.TryParse(listBlock.OrderedStart, out var startNumber) ? startNumber : 1;
                foreach (var item in listBlock)
                {
                    var context = new ListContext(listBlock.IsOrdered, ordinal);
                    if (listBlock.IsOrdered)
                    {
                        ordinal++;
                    }
                    if (item is ContainerBlock itemContainer)
                    {
                        foreach (var child in itemContainer)
                        {
                            Collect(child, inQuote, context, items);
                        }
                    }
                }
                break;
            case LeafBlock leaf when leaf.Inline is not null:
                items.Add(new BlockItem(KindFor(inQuote, list), 0, list?.Ordinal ?? 0, leaf, null, string.Empty));
                break;
            case ContainerBlock container:
                foreach (var child in container)
                {
                    Collect(child, inQuote, list, items);
                }
                break;
        }
    }

    /// <summary>块类型优先级与 Mac 版 BlockKind 一致：标题 &gt; 代码块 &gt; 列表 &gt; 引用 &gt; 普通段落。</summary>
    private static BlockKind KindFor(bool inQuote, ListContext? list) => list switch
    {
        { IsOrdered: true } => BlockKind.OrderedList,
        { } => BlockKind.UnorderedList,
        _ => inQuote ? BlockKind.BlockQuote : BlockKind.Paragraph,
    };

    private static string AppendCodeBlock(Paragraph paragraph, CodeBlock code, BlockStyle style)
    {
        var body = new StringBuilder();
        var firstLine = true;
        foreach (var rawLine in code.Lines.ToString().Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (!firstLine)
            {
                paragraph.Inlines.Add(new LineBreak());
                body.Append('\n');
            }
            firstLine = false;
            if (line.Length > 0)
            {
                var run = new Run(line);
                style.ApplyCodeFont(run);
                paragraph.Inlines.Add(run);
            }
            body.Append(line);
        }
        return body.ToString().TrimEnd('\n');
    }

    private static string AppendPlainLines(Paragraph paragraph, string rawText, BlockStyle style)
    {
        var body = new StringBuilder();
        foreach (var line in rawText.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');
            if (body.Length > 0)
            {
                paragraph.Inlines.Add(new LineBreak());
                body.Append('\n');
            }
            var run = new Run(trimmed) { FontSize = style.FontSize, FontWeight = style.FontWeight };
            paragraph.Inlines.Add(run);
            body.Append(trimmed);
        }
        return body.ToString();
    }

    private static string AppendInlines(Paragraph paragraph, ContainerInline? inline, BlockStyle style)
    {
        var writer = new InlineWriter(paragraph, style);
        if (inline is not null)
        {
            foreach (var node in inline)
            {
                writer.Write(node, new InlineStyle(false, false, false, false, null));
            }
        }
        writer.Flush();
        return writer.Text.ToString();
    }

    private static System.Windows.Documents.Inline CreatePrefix(BlockStyle style)
    {
        var label = new TextBlock
        {
            Text = style.Prefix,
            Width = style.PrefixWidth,
            FontSize = style.FontSize,
            FontWeight = style.FontWeight,
            FontFamily = style.FontFamily,
        };
        label.SetResourceReference(
            TextBlock.ForegroundProperty,
            style.SecondaryText ? "TextSecondaryBrush" : "TextPrimaryBrush");
        // 首行缩进为负值形成悬挂缩进：符号占一个固定宽度的占位，正文从缩进位置开始。
        return new InlineUIContainer(label);
    }

    private static void ApplyParagraphStyle(Paragraph paragraph, BlockStyle style)
    {
        paragraph.FontSize = style.FontSize;
        paragraph.FontWeight = style.FontWeight;
        paragraph.FontFamily = style.FontFamily;
        paragraph.SetResourceReference(
            TextElement.ForegroundProperty,
            style.SecondaryText ? "TextSecondaryBrush" : "TextPrimaryBrush");
        paragraph.LineStackingStrategy = LineStackingStrategy.MaxHeight;
        paragraph.LineHeight = Math.Ceiling(style.FontFamily.LineSpacing * style.FontSize) + style.ExtraLineSpacing;

        switch (style.Kind)
        {
            case BlockKind.Heading:
                paragraph.Margin = new Thickness(0, 6, 0, 5);
                break;
            case BlockKind.Paragraph:
                paragraph.Margin = new Thickness(0, 0, 0, 7);
                break;
            case BlockKind.UnorderedList:
            case BlockKind.OrderedList:
                paragraph.Margin = new Thickness(18, 0, 0, 3);
                paragraph.TextIndent = -18;
                break;
            case BlockKind.BlockQuote:
                paragraph.Margin = new Thickness(14, 0, 0, 5);
                paragraph.TextIndent = -14;
                break;
            case BlockKind.CodeBlock:
                paragraph.Margin = new Thickness(9, 0, 0, 8);
                paragraph.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                paragraph.LineHeight = Math.Ceiling(style.FontFamily.LineSpacing * style.FontSize) + 3;
                break;
        }
    }

    private sealed class InlineWriter
    {
        private readonly Paragraph paragraph;
        private readonly BlockStyle style;
        private readonly StringBuilder text = new();
        private readonly StringBuilder pendingText = new();
        private InlineStyle pending;
        private bool hasPending;

        public InlineWriter(Paragraph paragraph, BlockStyle style)
        {
            this.paragraph = paragraph;
            this.style = style;
        }

        public StringBuilder Text => text;

        public void Write(MdInline node, InlineStyle state)
        {
            switch (node)
            {
                case LiteralInline literal:
                    Append(literal.Content.ToString(), state);
                    break;
                case LineBreakInline:
                    Flush();
                    paragraph.Inlines.Add(new LineBreak());
                    text.Append('\n');
                    break;
                case CodeInline code:
                    Append(code.Content.ToString(), state with { IsCode = true });
                    break;
                case EmphasisInline emphasis:
                    var isStrike = emphasis.DelimiterChar == '~';
                    var nested = state with
                    {
                        Bold = state.Bold || (!isStrike && emphasis.DelimiterCount >= 2),
                        Italic = state.Italic || (!isStrike && emphasis.DelimiterCount % 2 == 1),
                        Strikethrough = state.Strikethrough || (isStrike && emphasis.DelimiterCount >= 2),
                    };
                    foreach (var child in emphasis)
                    {
                        Write(child, nested);
                    }
                    break;
                case LinkInline link:
                    var linked = state with { LinkURL = link.Url ?? state.LinkURL };
                    foreach (var child in link)
                    {
                        Write(child, linked);
                    }
                    break;
                case AutolinkInline autolink:
                    var url = autolink.IsEmail ? "mailto:" + autolink.Url : autolink.Url;
                    Append(autolink.Url, state with { LinkURL = url });
                    break;
                case HtmlInline html:
                    Append(html.Tag ?? string.Empty, state);
                    break;
                case DelimiterInline:
                    break;
                case ContainerInline container:
                    foreach (var child in container)
                    {
                        Write(child, state);
                    }
                    break;
                default:
                    Append(node.ToString() ?? string.Empty, state);
                    break;
            }
        }

        private void Append(string value, InlineStyle state)
        {
            if (value.Length == 0)
            {
                return;
            }
            if (hasPending && !state.Equals(pending))
            {
                Flush();
            }
            pending = state;
            hasPending = true;
            pendingText.Append(value);
            text.Append(value);
        }

        public void Flush()
        {
            if (!hasPending)
            {
                return;
            }
            paragraph.Inlines.Add(CreateInline(pendingText.ToString(), pending));
            pendingText.Clear();
            hasPending = false;
        }

        private System.Windows.Documents.Inline CreateInline(string value, InlineStyle state)
        {
            var run = new Run(value);
            if (state.IsCode)
            {
                style.ApplyCodeFont(run);
                run.SetResourceReference(TextElement.BackgroundProperty, "CodeBackgroundBrush");
            }
            if (state.Bold)
            {
                run.FontWeight = FontWeights.Bold;
            }
            if (state.Italic)
            {
                run.FontStyle = FontStyles.Italic;
            }
            if (state.Strikethrough)
            {
                run.TextDecorations = TextDecorations.Strikethrough;
            }
            if (state.LinkURL is null || !Uri.TryCreate(state.LinkURL, UriKind.Absolute, out var uri))
            {
                return run;
            }

            var link = new Hyperlink(run)
            {
                NavigateUri = uri,
                ToolTip = uri.AbsoluteUri,
            };
            link.SetResourceReference(TextElement.ForegroundProperty, "LinkBrush");
            link.RequestNavigate += OnRequestNavigate;
            return link;
        }

        private static void OnRequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            e.Handled = true;
            try
            {
                Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or UriFormatException)
            {
                // 没有注册处理程序的协议直接忽略。
            }
        }
    }

    /// <summary>每种块的排版规则，数值取自 Mac 版 BlockStyle。</summary>
    private sealed record BlockStyle(BlockKind Kind, int Level, int Ordinal, double BaseFontSize)
    {
        public string Prefix => Kind switch
        {
            BlockKind.UnorderedList => "• ",
            BlockKind.OrderedList => $"{Ordinal}. ",
            BlockKind.BlockQuote => "│ ",
            _ => string.Empty,
        };

        public double PrefixWidth => Kind == BlockKind.BlockQuote ? 14 : 18;

        public bool SecondaryText => Kind == BlockKind.BlockQuote;

        public double ExtraLineSpacing => Kind == BlockKind.CodeBlock ? 0 : 2;

        public FontFamily FontFamily => Kind == BlockKind.CodeBlock
            ? CodeFontFamily
            : SystemFonts.MessageFontFamily;

        public double FontSize
        {
            get
            {
                switch (Kind)
                {
                    case BlockKind.Heading:
                    {
                        var scale = Level switch
                        {
                            1 => 1.34,
                            2 => 1.20,
                            3 => 1.10,
                            _ => 1.04,
                        };
                        return Math.Round(BaseFontSize * scale);
                    }
                    case BlockKind.CodeBlock:
                        return Math.Max(12, BaseFontSize - 1);
                    default:
                        return BaseFontSize;
                }
            }
        }

        public FontWeight FontWeight => Kind == BlockKind.Heading ? FontWeights.SemiBold : FontWeights.Regular;

        public void ApplyCodeFont(Run run)
        {
            run.FontFamily = FontFamily;
            run.FontSize = FontSize;
        }
    }
}
