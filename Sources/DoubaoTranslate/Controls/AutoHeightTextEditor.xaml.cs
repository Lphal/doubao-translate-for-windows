using System;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

namespace DoubaoTranslate.Controls;

/// <summary>高度随内容自适应的输入框，对应 Mac 版的 AutoHeightTextEditor。</summary>
public partial class AutoHeightTextEditor : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(AutoHeightTextEditor),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTextPropertyChanged));

    /// <summary>输入内容带有结构时提取出的 Markdown；普通文本为 null。</summary>
    public static readonly DependencyProperty FormattedTextProperty = DependencyProperty.Register(
        nameof(FormattedText),
        typeof(string),
        typeof(AutoHeightTextEditor),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty IsEditorFocusedProperty = DependencyProperty.Register(
        nameof(IsEditorFocused),
        typeof(bool),
        typeof(AutoHeightTextEditor),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsEditorFocusedChanged));

    public static readonly DependencyProperty MaxVisibleHeightProperty = DependencyProperty.Register(
        nameof(MaxVisibleHeight),
        typeof(double),
        typeof(AutoHeightTextEditor),
        new FrameworkPropertyMetadata(double.PositiveInfinity, FrameworkPropertyMetadataOptions.AffectsMeasure, OnMaxVisibleHeightChanged));

    private bool updatingDocument;

    public AutoHeightTextEditor()
    {
        InitializeComponent();
        ApplyMaxVisibleHeight(MaxVisibleHeight);
    }

    public event EventHandler? TranslateRequested;

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public string? FormattedText
    {
        get => (string?)GetValue(FormattedTextProperty);
        set => SetValue(FormattedTextProperty, value);
    }

    public bool IsEditorFocused
    {
        get => (bool)GetValue(IsEditorFocusedProperty);
        set => SetValue(IsEditorFocusedProperty, value);
    }

    public double MaxVisibleHeight
    {
        get => (double)GetValue(MaxVisibleHeightProperty);
        set => SetValue(MaxVisibleHeightProperty, value);
    }

    /// <summary>把键盘焦点放进输入框，光标移到末尾。</summary>
    public void FocusEditor()
    {
        editor.CaretPosition = editor.Document.ContentEnd;
        Keyboard.Focus(editor);
        editor.Focus();
    }

    private static void OnTextPropertyChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        ((AutoHeightTextEditor)dependencyObject).ApplyExternalText(e.NewValue as string ?? string.Empty);
    }

    private static void OnMaxVisibleHeightChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        ((AutoHeightTextEditor)dependencyObject).ApplyMaxVisibleHeight((double)e.NewValue);
    }

    private static void OnIsEditorFocusedChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        var editor = (AutoHeightTextEditor)dependencyObject;
        if ((bool)e.NewValue && !editor.editor.IsKeyboardFocused)
        {
            editor.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(editor.FocusEditor));
        }
    }

    private void ApplyMaxVisibleHeight(double height)
    {
        scroller.MaxHeight = double.IsNaN(height) ? double.PositiveInfinity : height;
    }

    /// <summary>外部（清空按钮、绑定）改了文字：整体替换文档并保持基础字体。</summary>
    private void ApplyExternalText(string text)
    {
        if (DocumentText() == text)
        {
            return;
        }

        var document = new FlowDocument { PagePadding = new Thickness(0) };
        var lines = text.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var paragraph = new Paragraph { Margin = new Thickness(0) };
            var line = lines[index].TrimEnd('\r');
            if (line.Length > 0)
            {
                paragraph.Inlines.Add(new Run(line));
            }
            document.Blocks.Add(paragraph);
        }

        updatingDocument = true;
        try
        {
            editor.Document = document;
            editor.CaretPosition = document.ContentEnd;
        }
        finally
        {
            updatingDocument = false;
        }
        UpdatePlaceholder();
    }

    private void OnEditorTextChanged(object sender, TextChangedEventArgs e)
    {
        if (updatingDocument)
        {
            return;
        }

        UpdatePlaceholder();
        var text = DocumentText();
        if (text != Text)
        {
            SetCurrentValue(FormattedTextProperty, null);
            SetCurrentValue(TextProperty, text);
        }
        var markdown = SelectionRichText.MarkdownFromDocument(editor.Document, text);
        if (FormattedText != markdown)
        {
            SetCurrentValue(FormattedTextProperty, markdown);
        }
    }

    private void UpdatePlaceholder()
    {
        placeholder.Visibility = editor.Document.Blocks.Count == 0 || IsDocumentEmpty()
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private bool IsDocumentEmpty()
    {
        foreach (var block in editor.Document.Blocks)
        {
            if (block is not Paragraph paragraph)
            {
                return false;
            }
            if (paragraph.Inlines.Count > 0)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 文档的纯文本：段落之间以 "\n" 分隔，末尾不带换行（与 NSTextView.string 一致）。
    /// </summary>
    private string DocumentText()
    {
        var builder = new StringBuilder();
        AppendBlocks(editor.Document.Blocks, builder);
        if (builder.Length > 0 && builder[^1] == '\n')
        {
            builder.Length--;
        }
        return builder.ToString();
    }

    private static void AppendBlocks(BlockCollection blocks, StringBuilder builder)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Paragraph paragraph:
                    AppendInlines(paragraph.Inlines, builder);
                    builder.Append('\n');
                    break;
                case Section section:
                    AppendBlocks(section.Blocks, builder);
                    break;
                case List list:
                    foreach (var item in list.ListItems)
                    {
                        AppendBlocks(item.Blocks, builder);
                    }
                    break;
                case Table table:
                    foreach (var rowGroup in table.RowGroups)
                    {
                        foreach (var row in rowGroup.Rows)
                        {
                            foreach (var cell in row.Cells)
                            {
                                AppendBlocks(cell.Blocks, builder);
                            }
                        }
                    }
                    break;
            }
        }
    }

    private static void AppendInlines(InlineCollection inlines, StringBuilder builder)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case Run run:
                    builder.Append(run.Text);
                    break;
                case LineBreak:
                    builder.Append('\n');
                    break;
                case Span span:
                    AppendInlines(span.Inlines, builder);
                    break;
            }
        }
    }

    private void OnEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Mac 版用 ⌘↩ 翻译，Windows 上对应 Ctrl+Enter。
        if (e.Key == Key.Return && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            TranslateRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnEditorGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!IsEditorFocused)
        {
            IsEditorFocused = true;
        }
    }

    private void OnEditorLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (IsEditorFocused)
        {
            IsEditorFocused = false;
        }
    }
}
