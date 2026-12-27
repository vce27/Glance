using Glance.Core;
using Xunit;

namespace Glance.Tests;

public class YoudaoVoiceTests
{
    // ① unit — URI
    [Fact]
    public void UriFor_encodes_text_and_type()
    {
        var uri = YoudaoVoice.UriFor("hello world", type: 1);
        Assert.Equal("https://dict.youdao.com/dictvoice?audio=hello%20world&type=1", uri.AbsoluteUri);
    }

    [Fact]
    public void UriFor_trims_and_defaults_type_us()
    {
        var uri = YoudaoVoice.UriFor("  hi  ");
        Assert.Contains("audio=hi", uri.AbsoluteUri);
        Assert.EndsWith("type=2", uri.AbsoluteUri);
    }

    // ⑥ empty
    [Fact]
    public void UriFor_empty_throws()
    {
        Assert.Throws<ArgumentException>(() => YoudaoVoice.UriFor(""));
        Assert.Throws<ArgumentException>(() => YoudaoVoice.UriFor("   "));
    }

    // ④ boundary + ⑥ empty download
    [Fact]
    public async Task TryDownloadAsync_returns_null_for_empty_or_too_long()
    {
        var handler = new CountingHandler();
        using var http = new HttpClient(handler);
        Assert.Null(await YoudaoVoice.TryDownloadAsync("  ", http));
        Assert.Null(await YoudaoVoice.TryDownloadAsync(new string('a', YoudaoVoice.MaxDictChars + 1), http));
        Assert.Equal(0, handler.Calls); // short-circuit, no HTTP
    }

    [Fact]
    public async Task TryDownloadAsync_boundary_max_chars_still_requests()
    {
        var handler = new BytesHandler(new byte[300]);
        using var http = new HttpClient(handler);
        var text = new string('a', YoudaoVoice.MaxDictChars);
        var got = await YoudaoVoice.TryDownloadAsync(text, http);
        Assert.NotNull(got);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("hello", true)]
    [InlineData("hello world", true)]
    [InlineData("Disable all mods", false)] // 3 tokens → skip network
    [InlineData("三个可疑模组都禁用了？", false)] // sentence punct
    [InlineData("你好", true)]
    [InlineData("", false)]
    public void ShouldTryDictVoice(string text, bool expected)
        => Assert.Equal(expected, YoudaoVoice.ShouldTryDictVoice(text));

    // ⑤ exception / HTTP error
    [Fact]
    public async Task TryDownloadAsync_returns_null_on_http_error()
    {
        using var http = new HttpClient(new FailHandler(System.Net.HttpStatusCode.InternalServerError));
        Assert.Null(await YoudaoVoice.TryDownloadAsync("hello", http));
    }

    [Fact]
    public async Task TryDownloadAsync_returns_null_on_transport_exception()
    {
        using var http = new HttpClient(new ThrowHandler());
        Assert.Null(await YoudaoVoice.TryDownloadAsync("hello", http));
    }

    [Fact]
    public async Task TryDownloadAsync_returns_null_on_cancel()
    {
        using var http = new HttpClient(new HangHandler());
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Null(await YoudaoVoice.TryDownloadAsync("hello", http, ct: cts.Token));
    }

    // ④ payload size boundary
    [Theory]
    [InlineData(255, false)]
    [InlineData(256, true)]
    [InlineData(300, true)]
    public async Task TryDownloadAsync_min_audio_bytes(int size, bool ok)
    {
        using var http = new HttpClient(new BytesHandler(new byte[size]));
        var got = await YoudaoVoice.TryDownloadAsync("hello", http);
        Assert.Equal(ok, got is not null);
    }

    [Fact]
    public async Task TryDownloadAsync_accepts_audio_bytes()
    {
        var payload = new byte[300];
        Array.Fill(payload, (byte)0xFF);
        using var http = new HttpClient(new BytesHandler(payload));
        var got = await YoudaoVoice.TryDownloadAsync("hello", http);
        Assert.NotNull(got);
        Assert.Equal(300, got!.Length);
    }

    // ⑦ repeat / idempotent
    [Fact]
    public async Task TryDownloadAsync_repeat_same_text_independent()
    {
        var handler = new BytesHandler(new byte[300]);
        using var http = new HttpClient(handler);
        var a = await YoudaoVoice.TryDownloadAsync("hello", http);
        var b = await YoudaoVoice.TryDownloadAsync("hello", http);
        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.Equal(2, handler.Calls);
        Assert.Equal(a!.Length, b!.Length);
    }

    // ② live integration (network) — headword ok, sentence falls back null
    [SkippableFact]
    public async Task Live_dictvoice_headword_ok_sentence_null()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        byte[]? hello;
        try { hello = await YoudaoVoice.TryDownloadAsync("hello", http); }
        catch (Exception ex) { throw new SkipException("network: " + ex.Message); }

        Skip.If(hello is null, "dictvoice blocked or unreachable");
        Assert.True(hello!.Length >= 256);

        var sentence = await YoudaoVoice.TryDownloadAsync("Disable all mods", http);
        Assert.Null(sentence); // 有道对句子常 500 → 应回退 SAPI
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[300]),
            });
        }
    }

    private sealed class FailHandler : HttpMessageHandler
    {
        private readonly System.Net.HttpStatusCode _code;
        public FailHandler(System.Net.HttpStatusCode code) => _code = code;
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(_code));
    }

    private sealed class ThrowHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("boom");
    }

    private sealed class HangHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
        }
    }

    private sealed class BytesHandler : HttpMessageHandler
    {
        private readonly byte[] _bytes;
        public int Calls { get; private set; }
        public BytesHandler(byte[] bytes) => _bytes = bytes;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(_bytes),
            });
        }
    }
}
