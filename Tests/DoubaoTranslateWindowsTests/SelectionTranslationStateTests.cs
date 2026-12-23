using System.Reflection;
using DoubaoTranslate;
using DoubaoTranslateCore;
using Xunit;

namespace DoubaoTranslateWindowsTests;

public sealed class SelectionTranslationStateTests
{
    [Fact]
    public void PreparingSelectionReplacesOldContentBeforeWindowIsShown()
    {
        var settings = new AppSettings(SettingsStore.CreateInMemoryStore());
        var model = new AppModel(TranslationAPI.Shared, settings);
        model.PrepareSelectionTranslation("old source");
        var state = typeof(AppModel).GetField("selectionOutput", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(model)!;
        var fields = BindingFlags.Instance | BindingFlags.Public;
        state.GetType().GetField("Result", fields)!.SetValue(state, new TranslationResult("old source", "old result", null, "en", TranslationService.Doubao, null));
        state.GetType().GetField("ErrorMessage", fields)!.SetValue(state, "old error");

        model.PrepareSelectionTranslation("new source");

        Assert.True(model.IsTranslatingSelection);
        Assert.Equal("new source", model.CurrentDisplayedSourceText);
        Assert.Null(model.SelectionResult);
        Assert.Null(model.SelectionErrorMessage);
    }

    [Fact]
    public void PreparingSelectionRespectsRichTextSetting()
    {
        var model = new AppModel(TranslationAPI.Shared, new AppSettings(SettingsStore.CreateInMemoryStore()));
        var state = typeof(AppModel).GetField("selectionOutput", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(model)!;
        var request = state.GetType().GetField("Request", BindingFlags.Instance | BindingFlags.Public)!;
        model.PrepareSelectionTranslation("source", "# source");
        Assert.Null(((TranslationRequest)request.GetValue(state)!).FormattedText);
        model.SetRichTextMode(RichTextMode.Simple);
        model.PrepareSelectionTranslation("source", "# source");
        Assert.Equal("# source", ((TranslationRequest)request.GetValue(state)!).FormattedText);
        Assert.Equal(RichTextMode.Simple, ((TranslationRequest)request.GetValue(state)!).RichTextMode);
    }
}
