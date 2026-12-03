using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace DoubaoTranslate;

/// <summary>
/// 跟随系统浅色 / 深色模式。WPF 没有系统语义色，这里在启动时读取一次系统设置，
/// 换上对应的画刷字典（UITheme.xaml 里的样式都通过 DynamicResource 引用这些画刷）。
/// </summary>
public static class ThemeManager
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool IsSystemUsingLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
        var value = key?.GetValue("AppsUseLightTheme");
        return value is int light ? light != 0 : true;
    }

    public static void ApplySystemTheme()
    {
        var resources = Application.Current.Resources;
        var dictionaryName = IsSystemUsingLightTheme() ? "Light.xaml" : "Dark.xaml";
        var source = new Uri($"pack://application:,,,/DoubaoTranslate;component/Themes/{dictionaryName}");
        var dictionaries = resources.MergedDictionaries;
        for (var index = dictionaries.Count - 1; index >= 0; index--)
        {
            var existing = dictionaries[index].Source?.ToString();
            if (existing is not null && (existing.EndsWith("Light.xaml", StringComparison.Ordinal) ||
                                         existing.EndsWith("Dark.xaml", StringComparison.Ordinal)))
            {
                dictionaries.RemoveAt(index);
            }
        }
        dictionaries.Insert(0, new ResourceDictionary { Source = source });

        // Windows 11 带 Segoe Fluent Icons；Windows 10 退回到 Segoe MDL2 Assets（码位相同）。
        var fluentAvailable = false;
        foreach (var family in Fonts.SystemFontFamilies)
        {
            if (string.Equals(family.Source, "Segoe Fluent Icons", StringComparison.OrdinalIgnoreCase))
            {
                fluentAvailable = true;
                break;
            }
        }
        if (!fluentAvailable)
        {
            resources["IconFontFamily"] = new FontFamily("Segoe MDL2 Assets");
        }
    }
}
