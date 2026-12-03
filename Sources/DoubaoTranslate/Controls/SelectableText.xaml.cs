using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace DoubaoTranslate.Controls;

/// <summary>高度随内容自适应的可选文本视图，对应 Mac 版的 SelectableText。</summary>
public partial class SelectableText : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(SelectableText),
        new FrameworkPropertyMetadata(
            string.Empty,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            OnContentChanged));

    public static readonly DependencyProperty IsMarkdownProperty = DependencyProperty.Register(
        nameof(IsMarkdown),
        typeof(bool),
        typeof(SelectableText),
        new FrameworkPropertyMetadata(
            false,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            OnContentChanged));

    /// <summary>最大可见高度；NaN 表示不参与自适应，由外层布局决定尺寸。</summary>
    public static readonly DependencyProperty MaxVisibleHeightProperty = DependencyProperty.Register(
        nameof(MaxVisibleHeight),
        typeof(double),
        typeof(SelectableText),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure, OnMaxVisibleHeightChanged));

    public SelectableText()
    {
        InitializeComponent();
        ApplyMaxVisibleHeight(MaxVisibleHeight);
        Render();
    }

    /// <summary>字号变化（继承或显式设置）后需要重新排版文档。</summary>
    static SelectableText()
    {
        FontSizeProperty.OverrideMetadata(
            typeof(SelectableText),
            new FrameworkPropertyMetadata(
                12.0,
                FrameworkPropertyMetadataOptions.Inherits,
                (dependencyObject, _) => ((SelectableText)dependencyObject).Render()));
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public bool IsMarkdown
    {
        get => (bool)GetValue(IsMarkdownProperty);
        set => SetValue(IsMarkdownProperty, value);
    }

    public double MaxVisibleHeight
    {
        get => (double)GetValue(MaxVisibleHeightProperty);
        set => SetValue(MaxVisibleHeightProperty, value);
    }

    private static void OnContentChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        ((SelectableText)dependencyObject).Render();
    }

    private static void OnMaxVisibleHeightChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        ((SelectableText)dependencyObject).ApplyMaxVisibleHeight((double)e.NewValue);
    }

    private void ApplyMaxVisibleHeight(double height)
    {
        var unconstrained = double.IsNaN(height);
        scroller.MaxHeight = unconstrained ? double.PositiveInfinity : height;
        VerticalAlignment = unconstrained ? VerticalAlignment.Stretch : VerticalAlignment.Top;
    }

    private void Render()
    {
        FlowDocument document;
        if (IsMarkdown && MarkdownTextRenderer.ToFlowDocument(Text, FontSize) is FlowDocument rendered)
        {
            document = rendered;
        }
        else
        {
            document = PlainDocument(Text);
        }
        document.PagePadding = new Thickness(0);
        viewer.Document = document;
    }

    private FlowDocument PlainDocument(string text)
    {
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
        return document;
    }
}
