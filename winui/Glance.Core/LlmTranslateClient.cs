using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Glance.Core;

public sealed class LlmTranslateClient
{
    private const string Prompt =
        "You are a professional translator. Translate the following text from {from} to {to}. Only output the translation, nothing else. Do not add explanations or notes.";
    private const string AutoPrompt =
        "You are a professional translator. Detect the source language and translate the following text to {to}. Only output the translation, nothing else. Do not add explanations or notes.";

    private readonly ProxiedHttp _http = new();

    public async Task<TextTranslationResult> TranslateAsync(
        string text,
        string from,
        string to,
        TranslatorSettings settings,
        CancellationToken ct = default)
    {
        var config = settings.LlmConfig;
        var template = from == "auto" ? AutoPrompt : Prompt;
        var system = template
            .Replace("{from}", LangLabel(from))
            .Replace("{to}", LangLabel(to));

        var body = new
        {
            model = config.Model,
            temperature = 0.3,
            messages = new[]
            {
                new { role = "system", content = system },
                new { role = "user", content = text },
            },
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, config.BaseUrl.Trim());
        if (!string.IsNullOrWhiteSpace(config.ApiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
        req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        using var resp = await _http.Get(settings).SendAsync(req, ct);
        var respText = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException(FriendlyHttpError((int)resp.StatusCode));

        using var doc = JsonDocument.Parse(respText);
        var translated = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString()
            ?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(translated))
            throw new InvalidOperationException("模型没有返回译文，请重试");
        return new TextTranslationResult { TranslatedText = translated };
    }

    /// <summary>把 HTTP 状态码翻译成用户能看懂的中文提示，不再把原始响应体抛给界面。</summary>
    internal static string FriendlyHttpError(int statusCode) => statusCode switch
    {
        400 => "模型请求参数有误，请检查模型名称或接口地址",
        401 => "API Key 无效，请在设置中检查 LLM API Key",
        403 => "API Key 无权访问该模型，请检查账号权限或模型名称",
        404 => "接口地址或模型不存在，请检查 Base URL 和 Model",
        429 => "请求过于频繁或额度已用尽，请稍后重试",
        >= 500 => "模型服务暂时不可用，请稍后重试",
        _ => $"模型请求失败（HTTP {statusCode}），请检查接口配置",
    };

    private static string LangLabel(string code) => code switch
    {
        "auto" => "auto-detected language",
        "zh-CHS" => "Simplified Chinese",
        "zh-CHT" => "Traditional Chinese",
        "en" => "English",
        "ja" => "Japanese",
        "ko" => "Korean",
        "fr" => "French",
        "de" => "German",
        "ru" => "Russian",
        "es" => "Spanish",
        _ => code,
    };
}
