using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using DoubaoTranslateCore;

namespace DoubaoTranslate;

/// <summary>语言列表接口（对应 Mac 版 LanguageClient.swift），不需要登录态。</summary>
public sealed class TranslationLanguageClient
{
    private static readonly Uri Endpoint = new("https://www.doubao.com/samantha/plugin/translation/language_list");

    private static readonly HttpClient Client = CreateClient();

    public async Task<IReadOnlyList<Language>> FetchLanguagesAsync(CancellationToken cancellationToken = default)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(TimeSpan.FromSeconds(15));
        byte[] data;
        try
        {
            using var response = await Client.GetAsync(Endpoint, timeoutSource.Token);
            response.EnsureSuccessStatusCode();
            data = await response.Content.ReadAsByteArrayAsync();
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            throw TranslationAPIError.Disconnected();
        }

        return new TranslationLanguageResponseParser().Parse(data);
    }

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
        return client;
    }
}
