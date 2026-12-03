using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DoubaoTranslate;

/// <summary>
/// 图标。文字图标使用 Segoe Fluent Icons（码位取自微软官方码位表；
/// Windows 10 上 ThemeManager 会换成码位相同的 Segoe MDL2 Assets）。
/// Segoe 里没有对应字形的（翻译、箭头、拖拽把手、引号）用矢量路径自绘。
/// </summary>
public static class Icons
{
    public const string Pin = "\uE718";
    public const string Pinned = "\uE840";
    public const string Settings = "\uE713";
    public const string Cancel = "\uE711";
    public const string ChevronDown = "\uE70D";
    public const string ChevronDownSmall = "\uE96E";
    public const string Copy = "\uE8C8";
    public const string Volume = "\uE995";
    public const string Refresh = "\uE72C";
    public const string CheckMark = "\uE73E";
    public const string Down = "\uE74B";
    public const string Add = "\uE710";
    public const string Remove = "\uE738";
    public const string Error = "\uE783";
    public const string Contact = "\uE77B";
    public const string Paste = "\uE77F";
    public const string PowerButton = "\uE7E8";
    public const string SelectAll = "\uE8B3";

    /// <summary>窗口+外跳箭头，对应 Segoe 的 OpenInNewWindow，用于“打开翻译窗口”。</summary>
    public const string OpenWindow = "\uE8A7";

    /// <summary>“文 A”翻译图标，对应 SF Symbol 的 translate。</summary>
    public static readonly Geometry Translate = Geometry.Parse(
        "M2.5,3 L7.5,3 M5,3 L5,4.6 M2.4,5.6 L7.6,12.6 M7.6,5.6 L2.4,12.6 M9.6,12.6 L12.6,4.4 L15.6,12.6 M10.7,9.6 L14.5,9.6");

    /// <summary>语言栏里的向右箭头，对应 SF Symbol 的 arrow.right。</summary>
    public static readonly Geometry ArrowRight = Geometry.Parse(
        "M2,6 L10,6 M6.6,2.6 L10,6 L6.6,9.4");

    /// <summary>浮窗顶部的拖拽把手，对应 SF Symbol 的 equal。</summary>
    public static readonly Geometry DragGrip = Geometry.Parse("M5,6 L11,6 M5,9 L11,9");

    /// <summary>空状态里的引号，对应 SF Symbol 的 text.quote。</summary>
    public static readonly Geometry Quote = Geometry.Parse(
        "F1M6.8,3.5 C4.3,4.7 3,6.8 3,9.6 L3,12.5 L7.2,12.5 L7.2,8.2 L5,8.2 C5.1,6.4 6,5.2 7.6,4.5 Z " +
        "M13.8,3.5 C11.3,4.7 10,6.8 10,9.6 L10,12.5 L14.2,12.5 L14.2,8.2 L12,8.2 C12.1,6.4 13,5.2 14.6,4.5 Z");

    public static FontFamily IconFontFamily => (FontFamily)Application.Current.FindResource("IconFontFamily");

    /// <summary>生成一个文字图标；行高固定为字号 + 4，保证在按钮里垂直居中。</summary>
    public static TextBlock Glyph(string glyph, double fontSize)
    {
        var textBlock = new TextBlock
        {
            Text = glyph,
            FontFamily = IconFontFamily,
            FontSize = fontSize,
            LineHeight = fontSize + 4,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        TextOptions.SetTextFormattingMode(textBlock, TextFormattingMode.Ideal);
        return textBlock;
    }

    public static Path StrokeIcon(Geometry geometry, Brush stroke, double thickness = 1.2)
    {
        var path = new Path
        {
            Data = geometry,
            Stroke = stroke,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = 16,
            Height = 16,
            Stretch = Stretch.None,
        };
        return path;
    }
}
