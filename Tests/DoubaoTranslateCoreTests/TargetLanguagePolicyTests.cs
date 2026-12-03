using System.Collections.Generic;
using DoubaoTranslateCore;
using Xunit;

namespace DoubaoTranslateCore.Tests;

public sealed class TargetLanguagePolicyTests
{
    [Fact]
    public void ChineseTextDefaultsToEnglish()
    {
        Assert.Equal(
            "en",
            TargetLanguagePolicy.DefaultTargetCode("账单", LanguageCatalog.FallbackLanguages));
    }

    [Fact]
    public void NonChineseTextDefaultsToChinese()
    {
        Assert.Equal(
            "zh",
            TargetLanguagePolicy.DefaultTargetCode("Bills", LanguageCatalog.FallbackLanguages));
    }

    [Fact]
    public void UnavailablePreferenceFallsBackToFirstLanguage()
    {
        var languages = new List<Language> { new("fr", "法语", "Français") };

        Assert.Equal("fr", TargetLanguagePolicy.DefaultTargetCode("账单", languages));
    }

    [Fact]
    public void InfersChineseSourceForCJKText()
    {
        Assert.Equal("zh", TargetLanguagePolicy.InferredSourceCode("账单"));
        Assert.Equal("zh", TargetLanguagePolicy.InferredSourceCode("請求書"));
    }

    [Fact]
    public void InfersEnglishSourceForNonCJKText()
    {
        Assert.Equal("en", TargetLanguagePolicy.InferredSourceCode("Bills"));
        Assert.Equal("en", TargetLanguagePolicy.InferredSourceCode("Перевод"));
    }
}
