using System.Linq;
using DoubaoTranslateCore;
using Xunit;

namespace DoubaoTranslateCore.Tests;

public sealed class ArticleStreamParserTests
{
    private static TranslationRequest MakeRequest(string text = "Hello, world", string? formattedText = null) =>
        new(text, null, "zh", TranslationService.Doubao, formattedText);

    [Fact]
    public void ArticleStreamCombinesJsonEvents()
    {
        var body = """
        event: json
        data: {"data":{"items":[{"index":1,"res":"世界","detect_lang":"en"}]}}

        event: json
        data: {"data":{"items":[{"index":0,"res":"你好，"}]}}

        event: done
        data: {}
        """;
        var result = ArticleStreamTranslationParser.Parse(body, logID: "stream-log", request: MakeRequest());

        Assert.Equal("你好，世界", result.TranslatedText);
        Assert.Equal("en", result.DetectedSourceLanguageCode);
        Assert.Equal("stream-log", result.LogID);
    }

    [Fact]
    public void ArticleStreamCombinesCrLfEvents()
    {
        var body = "data: {\"data\":{\"items\":[{\"index\":0,\"res\":\"你好，\"}]}}\r\n\r\n" +
                   "data: {\"data\":{\"items\":[{\"index\":1,\"res\":\"世界\"}]}}\r\n\r\n";

        var result = ArticleStreamTranslationParser.Parse(body, logID: null, request: MakeRequest());

        Assert.Equal("你好，世界", result.TranslatedText);
    }

    [Fact]
    public void ArticleStreamReportsExpiredLogin()
    {
        var body = @"data: {""code"":710012001,""msg"":""登录已过期""}";
        var request = new TranslationRequest("Hello", null, "zh", TranslationService.Huoshan);

        var error = Assert.Throws<TranslationApiException>(() =>
            ArticleStreamTranslationParser.Parse(body, logID: null, request));

        Assert.Equal(TranslationAPIErrorKind.AuthenticationExpired, error.Kind);
    }

    [Fact]
    public void TranslationServicesUsePluginEngineCodes()
    {
        Assert.Equal("0", TranslationService.Huoshan.ServiceCode());
        Assert.Equal("1", TranslationService.Doubao.ServiceCode());
        Assert.Equal("3", TranslationService.Microsoft.ServiceCode());
        Assert.Equal(3, TranslationServiceExtensions.AllCases.Select(service => service.ServiceCode()).Distinct().Count());
    }

    [Fact]
    public void FormattedRequestPreservesMarkdownForTranslation()
    {
        var request = MakeRequest(
            text: "Title\nOpening paragraph.",
            formattedText: "# Title\n\nOpening paragraph.");
        Assert.Equal("# Title\n\nOpening paragraph.", request.NormalizedFormattedText);
        Assert.Equal("# Title\n\nOpening paragraph.", request.ApiText);

        var plainRequest = MakeRequest(text: "Plain text");

        Assert.Null(plainRequest.NormalizedFormattedText);
        Assert.Equal("Plain text", plainRequest.ApiText);
    }

    [Fact]
    public void FormattedStreamResultKeepsFormattingFlag()
    {
        var body = @"data: {""data"":{""items"":[{""index"":0,""res"":""## 标题\n\n正文"",""detect_lang"":""en""}]}}";
        var request = new TranslationRequest(
            "Title\nBody", null, "zh", TranslationService.Doubao, "## Title\n\nBody");

        var result = ArticleStreamTranslationParser.Parse(body, logID: null, request);

        Assert.True(result.IsFormatted);
        Assert.Equal("## 标题\n\n正文", result.TranslatedText);
    }
}
