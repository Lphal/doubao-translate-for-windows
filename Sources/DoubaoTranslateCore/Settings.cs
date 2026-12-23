using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace DoubaoTranslateCore;

public enum RichTextMode { None, Simple, Enhanced }

public enum GlobalShortcutOption
{
    OptionD,
    ControlOptionT,
    CommandShiftT,
    Disabled,
}

public static class GlobalShortcutOptionExtensions
{
    public static readonly IReadOnlyList<GlobalShortcutOption> AllCases =
    [
        GlobalShortcutOption.OptionD,
        GlobalShortcutOption.ControlOptionT,
        GlobalShortcutOption.CommandShiftT,
        GlobalShortcutOption.Disabled,
    ];

    public static string DisplayName(this GlobalShortcutOption option) => option switch
    {
        GlobalShortcutOption.OptionD => "Alt+D",
        GlobalShortcutOption.ControlOptionT => "Ctrl+Alt+T",
        GlobalShortcutOption.CommandShiftT => "Ctrl+Shift+T",
        GlobalShortcutOption.Disabled => "关闭",
        _ => option.ToString(),
    };

    /// <summary>持久化用的原始值；与 Mac 版的枚举原始值一致，因此保留了 macOS 的修饰键命名。</summary>
    public static string RawValue(this GlobalShortcutOption option) => option switch
    {
        GlobalShortcutOption.OptionD => "optionD",
        GlobalShortcutOption.ControlOptionT => "controlOptionT",
        GlobalShortcutOption.CommandShiftT => "commandShiftT",
        GlobalShortcutOption.Disabled => "disabled",
        _ => "disabled",
    };

    public static GlobalShortcutOption? FromRawValue(string? rawValue) => rawValue switch
    {
        "optionD" => GlobalShortcutOption.OptionD,
        "controlOptionT" => GlobalShortcutOption.ControlOptionT,
        "commandShiftT" => GlobalShortcutOption.CommandShiftT,
        "disabled" => GlobalShortcutOption.Disabled,
        _ => null,
    };
}

/// <summary>划词黑名单条目：这些应用里选中文字不自动弹出翻译。</summary>
public sealed record BlacklistedApp(string ProcessName, string Name);

public sealed class AppSettings
{
    public const int TextMaxLinesLowerBound = 2;

    public const int TextMaxLinesUpperBound = 20;

    public const int DefaultTextMaxLines = 5;

    private static readonly JsonSerializerOptions ListJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static class Key
    {
        public const string TargetLanguage = "targetLanguageCode";
        public const string Service = "translationService";
        public const string Shortcut = "globalShortcut";
        public const string OnboardingCompleted = "onboardingCompleted";
        public const string SelectionTranslationEnabled = "selectionTranslationEnabled";
        public const string RichTextEnabled = "richTextEnabled";
        public const string RichTextMode = "richTextMode";
        public const string SelectionBlacklist = "selectionBlacklist";
        public const string SelectionResultMaxLines = "selectionResultMaxLines";
        public const string MainInputMaxLines = "mainInputMaxLines";
        public const string MainOutputMaxLines = "mainOutputMaxLines";
    }

    private readonly SettingsStore store;

    /// <summary>应用使用的默认配置文件：%LOCALAPPDATA%\DoubaoTranslate\settings.json。</summary>
    public static string DefaultStorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DoubaoTranslate",
        "settings.json");

    public static AppSettings Default { get; } = new(SettingsStore.CreateFileStore(DefaultStorePath));

    public AppSettings(SettingsStore store)
    {
        this.store = store;
    }

    public SettingsStore Store => store;

    public string? TargetLanguageCode
    {
        get => store.GetString(Key.TargetLanguage);
        set => store.SetString(Key.TargetLanguage, value);
    }

    public TranslationService Service
    {
        get => TranslationServiceExtensions.FromRawValue(store.GetString(Key.Service)) ?? TranslationService.Doubao;
        set => store.SetString(Key.Service, value.RawValue());
    }

    public GlobalShortcutOption Shortcut
    {
        get => GlobalShortcutOptionExtensions.FromRawValue(store.GetString(Key.Shortcut)) ?? GlobalShortcutOption.OptionD;
        set => store.SetString(Key.Shortcut, value.RawValue());
    }

    public bool OnboardingCompleted
    {
        get => store.GetBool(Key.OnboardingCompleted) ?? false;
        set => store.SetBool(Key.OnboardingCompleted, value);
    }

    /// <summary>划词总开关，默认开启。</summary>
    public bool SelectionTranslationEnabled
    {
        get => store.GetBool(Key.SelectionTranslationEnabled) ?? true;
        set => store.SetBool(Key.SelectionTranslationEnabled, value);
    }

    /// <summary>旧版开启时沿用增强保留；新安装默认不保留。</summary>
    public RichTextMode RichTextMode
    {
        get => store.GetString(Key.RichTextMode) switch
        {
            "none" => RichTextMode.None,
            "simple" => RichTextMode.Simple,
            "enhanced" => RichTextMode.Enhanced,
            null => store.GetBool(Key.RichTextEnabled) == true ? RichTextMode.Enhanced : RichTextMode.None,
            _ => RichTextMode.None,
        };
        set => store.SetString(Key.RichTextMode, value switch
        {
            RichTextMode.Simple => "simple",
            RichTextMode.Enhanced => "enhanced",
            _ => "none",
        });
    }

    /// <summary>划词黑名单：这些应用里选中文字不自动弹出翻译。</summary>
    public List<BlacklistedApp> SelectionBlacklist
    {
        get
        {
            var json = store.GetString(Key.SelectionBlacklist);
            if (json is null || json.Length == 0)
            {
                return [];
            }
            try
            {
                return JsonSerializer.Deserialize<List<BlacklistedApp>>(json, ListJsonOptions) ?? [];
            }
            catch (JsonException)
            {
                return [];
            }
        }
        set => store.SetString(Key.SelectionBlacklist, JsonSerializer.Serialize(value, ListJsonOptions));
    }

    public int SelectionResultMaxLines
    {
        get => MaxLines(Key.SelectionResultMaxLines);
        set => store.SetInt(Key.SelectionResultMaxLines, ClampedTextMaxLines(value));
    }

    public int MainInputMaxLines
    {
        get => MaxLines(Key.MainInputMaxLines);
        set => store.SetInt(Key.MainInputMaxLines, ClampedTextMaxLines(value));
    }

    public int MainOutputMaxLines
    {
        get => MaxLines(Key.MainOutputMaxLines);
        set => store.SetInt(Key.MainOutputMaxLines, ClampedTextMaxLines(value));
    }

    public static int ClampedTextMaxLines(int value) =>
        Math.Min(Math.Max(value, TextMaxLinesLowerBound), TextMaxLinesUpperBound);

    private int MaxLines(string key) => ClampedTextMaxLines(store.GetInt(key) ?? DefaultTextMaxLines);
}
