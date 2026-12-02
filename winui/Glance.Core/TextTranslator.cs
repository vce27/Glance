namespace Glance.Core;

public sealed class TextTranslator
{
    private readonly BingTranslateClient _bing = new();
    private readonly LlmTranslateClient _llm = new();

    public async Task<TextTranslationResult> TranslateAsync(
        string text,
        string from,
        string to,
        TranslatorSettings settings,
        CancellationToken ct = default)
    {
        return settings.TextTranslateEngine == TextTranslateEngine.Llm
            ? await _llm.TranslateAsync(text, from, to, settings, ct)
            : await _bing.TranslateAsync(text, from, to, settings, ct);
    }
}
