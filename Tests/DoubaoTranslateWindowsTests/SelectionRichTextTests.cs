using System;
using System.Threading;
using DoubaoTranslate;
using Xunit;

namespace DoubaoTranslateWindowsTests;

public sealed class SelectionRichTextTests
{
    [Fact]
    public void HtmlSelectionPreservesHeadingLastParagraphAndRelativeLink()
    {
        string? markdown = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                const string html = "Version:1.0\r\nSourceURL:https://example.com/docs/page\r\n" +
                    "<!--StartFragment--><h2>Check preview<a class='hash-link' href='#check'>#</a></h2>" +
                    "<p>Some introduction to the previewer.</p>" +
                    "<p>See the page on <a href='/preview'>XAML live preview</a> for details.</p><!--EndFragment-->";
                const string text = "Check preview#\nSome introduction to the previewer.\nSee the page on XAML live preview for details.";
                markdown = SelectionRichText.MarkdownFromRichText(null, html, text);
            }
            catch (Exception error)
            {
                failure = error;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.NotNull(markdown);
        Assert.StartsWith("#", markdown);
        Assert.Contains("on [XAML live preview](https://example.com/preview) for details.", markdown);
        Assert.DoesNotContain("preview#", markdown);
    }
}
