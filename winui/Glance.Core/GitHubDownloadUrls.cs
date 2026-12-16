namespace Glance.Core;

/// <summary>
/// Build CN-friendly download candidates for GitHub release / API URLs.
/// Mirrors fetch from GitHub server-side; direct github.com is often blocked or tiny in CN.
/// </summary>
public static class GitHubDownloadUrls
{
    /// <summary>
    /// CN GitHub mirrors. Final order is decided at download time by concurrent probe race;
    /// this list is only the candidate set (BrimDeck-style gh-proxy included).
    /// </summary>
    public static readonly string[] MirrorPrefixes =
    [
        "https://ghfast.top/",
        "https://ghproxy.net/",
        "https://mirror.ghproxy.com/",
        "https://gh-proxy.com/",
    ];

    public static bool IsGitHubHost(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        var host = uri.Host;
        return host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
               || host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<string> Candidates(string url)
    {
        if (!IsGitHubHost(url))
            return [url];

        foreach (var prefix in MirrorPrefixes)
        {
            if (url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return [url];
        }

        var list = new List<string>(MirrorPrefixes.Length + 1);
        foreach (var prefix in MirrorPrefixes)
            list.Add(prefix + url);
        list.Add(url);
        return list;
    }
}
