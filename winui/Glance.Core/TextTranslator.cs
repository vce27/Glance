namespace Glance.Core;

public sealed class TextTranslator
{
    private readonly BingTranslateClient _bing = new();
    private readonly BuiltinTranslateClient _builtin = new();
    private readonly LlmTranslateClient _llm = new();
    private readonly OfflineTranslateClient _offline = new();

    public OfflineMtPack OfflinePack => _offline.Pack;

    public async Task<TextTranslationResult> TranslateAsync(
        string text,
        string from,
        string to,
        TranslatorSettings settings,
        CancellationToken ct = default)
    {
        if (settings.TextTranslateEngine == TextTranslateEngine.Offline)
            return await _offline.TranslateAsync(text, from, to, settings, ct);

        var proxy = ProxyResolver.Resolve(settings);
        try
        {
            return await (settings.TextTranslateEngine switch
            {
                TextTranslateEngine.Bing => _bing.TranslateAsync(text, from, to, settings, ct),
                TextTranslateEngine.Google => _builtin.GoogleAsync(text, from, to, proxy, ct),
                TextTranslateEngine.Microsoft => _builtin.MicrosoftAsync(text, from, to, proxy, ct),
                TextTranslateEngine.Transmart => _builtin.TransmartAsync(text, from, to, proxy, ct),
                TextTranslateEngine.Yandex => _builtin.YandexAsync(text, from, to, proxy, ct),
                TextTranslateEngine.Iciba => _builtin.IcibaAsync(text, from, to, proxy, ct),
                TextTranslateEngine.Llm => _llm.TranslateAsync(text, from, to, settings, ct),
                _ => _bing.TranslateAsync(text, from, to, settings, ct),
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException
            && _offline.Pack.IsInstalled() && OfflineTranslateClient.CanTranslate(text, from, to))
        {
            return await _offline.TranslateAsync(text, from, to, settings, ct);
        }
    }
}
