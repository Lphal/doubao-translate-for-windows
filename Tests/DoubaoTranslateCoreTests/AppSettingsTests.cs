using System.Collections.Generic;
using DoubaoTranslateCore;
using Xunit;

namespace DoubaoTranslateCore.Tests;

public sealed class AppSettingsTests
{
    private static SettingsStore MakeStore() => SettingsStore.CreateInMemoryStore();

    [Fact]
    public void SelectionTranslationDefaultsToEnabled()
    {
        var settings = new AppSettings(MakeStore());

        Assert.True(settings.SelectionTranslationEnabled);
        Assert.Empty(settings.SelectionBlacklist);
    }

    [Fact]
    public void SelectionTranslationTogglePersists()
    {
        var store = MakeStore();
        var settings = new AppSettings(store);
        settings.SelectionTranslationEnabled = false;

        Assert.False(new AppSettings(store).SelectionTranslationEnabled);
    }

    [Fact]
    public void RichTextDefaultsOffAndPersists()
    {
        var store = MakeStore();
        var settings = new AppSettings(store);
        Assert.Equal(RichTextMode.None, settings.RichTextMode);
        store.SetBool("richTextEnabled", true);
        Assert.Equal(RichTextMode.Enhanced, settings.RichTextMode);
        foreach (var mode in new[] { RichTextMode.None, RichTextMode.Simple, RichTextMode.Enhanced })
        {
            settings.RichTextMode = mode;
            Assert.Equal(mode, new AppSettings(store).RichTextMode);
        }
    }

    [Fact]
    public void SelectionBlacklistRoundTrips()
    {
        var store = MakeStore();
        var settings = new AppSettings(store);
        var apps = new List<BlacklistedApp> { new("code.exe", "示例") };
        settings.SelectionBlacklist = apps;

        Assert.Equal(apps, new AppSettings(store).SelectionBlacklist);
    }

    [Fact]
    public void TextHeightSettingsDefaultToFiveLines()
    {
        var settings = new AppSettings(MakeStore());

        Assert.Equal(5, settings.SelectionResultMaxLines);
        Assert.Equal(5, settings.MainInputMaxLines);
        Assert.Equal(5, settings.MainOutputMaxLines);
    }

    [Fact]
    public void TextHeightSettingsPersistAndClamp()
    {
        var store = MakeStore();
        var settings = new AppSettings(store);
        settings.SelectionResultMaxLines = 8;
        settings.MainInputMaxLines = 21;
        settings.MainOutputMaxLines = 1;

        var restored = new AppSettings(store);

        Assert.Equal(8, restored.SelectionResultMaxLines);
        Assert.Equal(20, restored.MainInputMaxLines);
        Assert.Equal(2, restored.MainOutputMaxLines);
    }
}
