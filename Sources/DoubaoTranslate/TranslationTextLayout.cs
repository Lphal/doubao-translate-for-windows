using System;
using System.Windows;
using System.Windows.Media;

namespace DoubaoTranslate;

/// <summary>按指定行数换算最大可见高度，与结果文本控件的实际排版行高一致。</summary>
public static class TextLineMetrics
{
    public static double MaxVisibleHeight(int lines, double fontSize)
    {
        var lineHeight = SystemFonts.MessageFontFamily.LineSpacing * fontSize;
        return Math.Ceiling(lineHeight * lines);
    }
}

public static class TranslationTextLayout
{
    public const double ResultFontSize = 15;

    public const double InputFontSize = 14;

    public static double ResultMaxVisibleHeight(int lines) =>
        TextLineMetrics.MaxVisibleHeight(lines, ResultFontSize);

    public static double InputMaxVisibleHeight(int lines) =>
        TextLineMetrics.MaxVisibleHeight(lines, InputFontSize);
}

/// <summary>直接存在设置存储里、不属于 AppSettings 的偏好键，与 Mac 版的 UserDefaults 键名一致。</summary>
public static class PreferenceKeys
{
    public const string PinMainWindowOnTop = "pinMainWindowOnTop";

    public const string PinSelectionPanelOnTop = "pinSelectionPanelOnTop";
}
