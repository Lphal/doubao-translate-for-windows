using System;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using DoubaoTranslate;
using DoubaoTranslateCore;
using Xunit;

namespace DoubaoTranslateWindowsTests;

public sealed class FormattedTranslationConcurrencyTests
{
    [Fact]
    public async Task SimpleModeSendsFormattedTextInOneRequest()
    {
        const string markdown = "# title\n\nbefore [link](https://example.com) after";
        var handler = new FakeHandler();
        var result = await RunOnSta(async () =>
        {
            using var cookies = new WebView2CookieStore("", "");
            var api = new TranslationAPI(new AppSettings(SettingsStore.CreateInMemoryStore()), cookies);
            typeof(TranslationAPI).GetField("client", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(api, new HttpClient(handler));
            return await api.TranslateAsync(new TranslationRequest("title before link after", null, "zh", TranslationService.Doubao, markdown, RichTextMode.Simple));
        });
        Assert.Equal(1, handler.Count);
        Assert.Equal("T:" + markdown, result.TranslatedText);
        Assert.True(result.IsFormatted);
    }

    [Fact]
    public async Task FragmentsRunConcurrentlyWithLimitAndPreserveLinksAndOrder()
    {
        var handler = new FakeHandler();
        var result = await RunOnSta(async () =>
        {
            using var cookies = new WebView2CookieStore("", "");
            var api = new TranslationAPI(new AppSettings(SettingsStore.CreateInMemoryStore()), cookies);
            typeof(TranslationAPI).GetField("client", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(api, new HttpClient(handler));
            return await api.TranslateAsync(new TranslationRequest("title before link after second third", null, "zh", TranslationService.Doubao,
                "# title\n\nbefore [link](https://example.com) after\n\nsecond\n\nthird"));
        });

        Assert.Equal("# T:title\n\nT:before [T:link](https://example.com) T:after\n\nT:second\n\nT:third", result.TranslatedText);
        Assert.True(result.IsFormatted);
        Assert.Equal(6, handler.Count);
        Assert.InRange(handler.Maximum, 2, 3);
    }

    [Fact]
    public async Task FailedFragmentCancelsOtherWorkAndReportsFailure()
    {
        var handler = new FakeHandler { FailTitle = true };
        await Assert.ThrowsAsync<TranslationApiException>(() => RunOnSta(async () =>
        {
            using var cookies = new WebView2CookieStore("", "");
            var api = new TranslationAPI(new AppSettings(SettingsStore.CreateInMemoryStore()), cookies);
            typeof(TranslationAPI).GetField("client", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(api, new HttpClient(handler));
            return await api.TranslateAsync(new TranslationRequest("title before link after second", null, "zh", TranslationService.Doubao,
                "# title\n\nbefore [link](https://example.com) after\n\nsecond"));
        }));
        Assert.InRange(handler.Maximum, 2, 3);
        Assert.True(handler.Cancelled > 0);
        Assert.Equal(0, handler.Active);
    }

    [Fact]
    public async Task CancellingBatchStopsRequests()
    {
        var handler = new FakeHandler();
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunOnSta(async () =>
        {
            using var cookies = new WebView2CookieStore("", "");
            var api = new TranslationAPI(new AppSettings(SettingsStore.CreateInMemoryStore()), cookies);
            typeof(TranslationAPI).GetField("client", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(api, new HttpClient(handler));
            var task = api.TranslateAsync(new TranslationRequest("title before link after", null, "zh", TranslationService.Doubao,
                "# title\n\nbefore [link](https://example.com) after"), cts.Token);
            cts.CancelAfter(20);
            return await task;
        }));
        Assert.True(handler.Cancelled > 0);
        Assert.Equal(0, handler.Active);
    }

    private static Task<T> RunOnSta<T>(Func<Task<T>> action)
    {
        var completion = new TaskCompletionSource<T>();
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { completion.SetResult(await action()); }
                catch (Exception error) { completion.SetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private int active;
        private int count;
        private int maximum;
        private int cancelled;
        public bool FailTitle { get; set; }
        public int Count => count;
        public int Maximum => maximum;
        public int Cancelled => cancelled;
        public int Active => active;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var now = Interlocked.Increment(ref active);
            Interlocked.Increment(ref count);
            int observed;
            do { observed = maximum; } while (now > observed && Interlocked.CompareExchange(ref maximum, now, observed) != observed);
            try
            {
                var json = await request.Content!.ReadAsStringAsync();
                using var document = JsonDocument.Parse(json);
                var text = document.RootElement.GetProperty("raw_text")[0].GetString();
                await Task.Delay(text == "title" ? (FailTitle ? 40 : 180) : (FailTitle ? 3000 : 60), cancellationToken);
                if (FailTitle && text == "title") throw new HttpRequestException("Synthetic failure");
                var payload = JsonSerializer.Serialize(new { data = new { items = new[] { new { index = 0, res = "T:" + text } } } });
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " + payload + "\n\n", Encoding.UTF8) };
            }
            catch (OperationCanceledException) { Interlocked.Increment(ref cancelled); throw; }
            finally { Interlocked.Decrement(ref active); }
        }
    }
}
