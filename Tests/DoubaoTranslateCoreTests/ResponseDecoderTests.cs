using System.Text;
using DoubaoTranslateCore;
using Xunit;

namespace DoubaoTranslateCore.Tests;

public sealed class ResponseDecoderTests
{
    private static TranslationRequest MakeRequest(string text = "账单") =>
        new(text, null, "en", TranslationService.Doubao);

    [Fact]
    public void DecodesDirectTranslationResult()
    {
        var data = Encoding.UTF8.GetBytes("""{"code":0,"data":{"translation":"Bills","detected_language":"zh"}}""");
        var result = APIResponseDecoder.DecodeTranslation(data, httpStatus: 200, logID: "log-1", request: MakeRequest());

        Assert.Equal("Bills", result.TranslatedText);
        Assert.Equal("zh", result.DetectedSourceLanguageCode);
        Assert.Equal("log-1", result.LogID);
        Assert.Equal(TranslationService.Doubao, result.Service);
    }

    [Fact]
    public void DecodesAlternateTranslationShape()
    {
        var data = Encoding.UTF8.GetBytes("""{"data":{"translate_result":{"result":"Bills"}}}""");
        var result = APIResponseDecoder.DecodeTranslation(data, httpStatus: 200, logID: null, request: MakeRequest());

        Assert.Equal("Bills", result.TranslatedText);
    }

    [Fact]
    public void ReportsExpiredLogin()
    {
        var data = Encoding.UTF8.GetBytes("""{"code":710012001,"msg":"登录已过期，请重新登录"}""");
        var error = Assert.Throws<TranslationApiException>(() =>
            APIResponseDecoder.DecodeTranslation(data, httpStatus: 200, logID: null, request: MakeRequest()));

        Assert.Equal(TranslationAPIErrorKind.AuthenticationExpired, error.Kind);
    }

    [Fact]
    public void RejectsInvalidTranslationPayload()
    {
        var data = Encoding.UTF8.GetBytes("""{"code":0,"data":{}}""");
        var error = Assert.Throws<TranslationApiException>(() =>
            APIResponseDecoder.DecodeTranslation(data, httpStatus: 200, logID: null, request: MakeRequest()));

        Assert.Equal(TranslationAPIErrorKind.InvalidResponse, error.Kind);
    }

    [Fact]
    public void DecodesAuthDisplayName()
    {
        var data = Encoding.UTF8.GetBytes("""{"data":{"user_id_str":"42","name":"测试用户"}}""");
        var state = APIResponseDecoder.DecodeAuth(data, httpStatus: 200);

        Assert.Equal(AuthState.SignedIn("测试用户"), state);
    }

    [Fact]
    public void InvalidLongInputFailsValidation()
    {
        var longRequest = new TranslationRequest(
            new string('a', TranslationRequest.MaximumTextLength + 1), null, "zh", TranslationService.Doubao);

        var error = Assert.Throws<TranslationValidationException>(longRequest.Validate);

        Assert.Equal(TranslationValidationErrorCode.TextTooLong, error.Code);
    }
}
