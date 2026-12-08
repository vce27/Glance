using System.Net;

namespace Glance.Core;

public static class ProxyResolver
{
    public static HttpClientHandler CreateHandler(TranslatorSettings settings, bool allowAutoRedirect = true)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = allowAutoRedirect };
        switch (settings.ProxyMode)
        {
            case ProxyMode.None:
                handler.UseProxy = false;
                break;
            case ProxyMode.Custom:
            {
                var proxy = Normalize(settings.CustomProxy);
                if (proxy is null)
                {
                    handler.UseProxy = false;
                }
                else
                {
                    handler.UseProxy = true;
                    handler.Proxy = new WebProxy(proxy);
                }
                break;
            }
            default:
                // System proxy: leave Proxy unset so HttpClientHandler uses OS defaults.
                handler.UseProxy = true;
                break;
        }
        return handler;
    }

    public static string CacheKey(TranslatorSettings settings, bool allowAutoRedirect = true)
        => $"{settings.ProxyMode}|{settings.CustomProxy}|{(allowAutoRedirect ? "1" : "0")}";

    public static string? Normalize(string? raw)
    {
        var t = raw?.Trim() ?? "";
        if (string.IsNullOrEmpty(t)) return null;
        return t.Contains("://", StringComparison.Ordinal) ? t : "http://" + t;
    }
}

/// <summary>One cached HttpClient per proxy setting.</summary>
public sealed class ProxiedHttp
{
    private HttpClient? _http;
    private string _key = "";
    private readonly object _gate = new();

    public HttpClient Get(
        TranslatorSettings settings,
        bool allowAutoRedirect = true,
        Action<HttpClient>? configure = null)
    {
        var key = ProxyResolver.CacheKey(settings, allowAutoRedirect);
        lock (_gate)
        {
            if (_http is not null && _key == key)
                return _http;

            // Do not Dispose the previous client — in-flight OCR/translate may still use it.
            // Proxy flips are rare; leaking one HttpClient is cheaper than breaking a request.
            var next = new HttpClient(ProxyResolver.CreateHandler(settings, allowAutoRedirect))
            {
                Timeout = TimeSpan.FromSeconds(30),
            };
            configure?.Invoke(next);
            _http = next;
            _key = key;
            return next;
        }
    }
}
