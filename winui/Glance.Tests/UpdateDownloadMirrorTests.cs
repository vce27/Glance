using Glance.Core;
using Xunit;

namespace Glance.Tests;

public class UpdateDownloadMirrorTests
{
    [Theory]
    [InlineData("https://github.com/vce27/Glance/releases/download/v0.0.34/Glance-0.0.34-full.nupkg", true)]
    [InlineData("https://api.github.com/repos/vce27/Glance/releases", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset-2e65be/x", true)]
    [InlineData("https://example.com/file.nupkg", false)]
    public void IsGitHubHost(string url, bool expected)
        => Assert.Equal(expected, GitHubDownloadUrls.IsGitHubHost(url));

    [Fact]
    public void Candidates_github_asset_puts_mirrors_before_direct()
    {
        var url = "https://github.com/vce27/Glance/releases/download/v0.0.34/Glance-0.0.34-full.nupkg";
        var list = GitHubDownloadUrls.Candidates(url);
        Assert.True(list.Count >= 2);
        Assert.StartsWith("https://ghfast.top/", list[0], StringComparison.OrdinalIgnoreCase);
        Assert.Equal(url, list[^1]);
        Assert.All(list.Take(list.Count - 1), u => Assert.Contains(url, u, StringComparison.Ordinal));
    }

    [Fact]
    public void Candidates_non_github_unchanged()
    {
        var url = "https://example.com/a.nupkg";
        Assert.Equal(new[] { url }, GitHubDownloadUrls.Candidates(url));
    }

    [Fact]
    public void Candidates_already_mirrored_not_double_wrapped()
    {
        var url = "https://ghfast.top/https://github.com/vce27/Glance/releases/download/v1/a.nupkg";
        Assert.Equal(new[] { url }, GitHubDownloadUrls.Candidates(url));
    }

    [Fact]
    public void Source_contract_download_uses_mirrors_race_and_resume()
    {
        var dl = TestSource.Fixture("MultiThreadFileDownloader.cs");
        Assert.Contains("GitHubDownloadUrls.Candidates", dl, StringComparison.Ordinal);
        Assert.Contains("RaceRankUrlsAsync", dl, StringComparison.Ordinal);
        Assert.Contains("RaceMetaAsync", dl, StringComparison.Ordinal);
        Assert.Contains("MetaTimeoutMinutes", dl, StringComparison.Ordinal);
        Assert.Contains("TryDownloadResumableAsync", dl, StringComparison.Ordinal);
        Assert.Contains(".partial", dl, StringComparison.Ordinal);
        Assert.Contains("RangeHeaderValue", dl, StringComparison.Ordinal);
        Assert.Contains("server ignored Range", dl, StringComparison.Ordinal);
        Assert.Contains("Task.WhenAll", dl, StringComparison.Ordinal);

        var upd = TestSource.Fixture("AppUpdateService.cs");
        Assert.Contains("GitHubDownloadUrls.Candidates", upd, StringComparison.Ordinal);
        Assert.Contains("SimpleWebSource", upd, StringComparison.Ordinal);
        Assert.Contains("LatestDownloadBaseUrl", upd, StringComparison.Ordinal);
        Assert.Contains("CheckTimeout", upd, StringComparison.Ordinal);
        Assert.DoesNotContain("new GithubSource", upd, StringComparison.Ordinal);
    }

    [Fact]
    public void Source_contract_resume_validates_content_range_and_apply_serializes_downloads()
    {
        var dl = TestSource.Fixture("MultiThreadFileDownloader.cs");
        var resumable = TestSource.MethodBody(dl, "private async Task<bool> TryDownloadResumableAsync");
        Assert.Contains("ContentRange", resumable, StringComparison.Ordinal);
        Assert.Contains("from != existing", resumable, StringComparison.Ordinal);
        Assert.Contains("RestartResumableAsync", dl, StringComparison.Ordinal);
        Assert.Contains("short download", resumable, StringComparison.Ordinal);

        var upd = TestSource.Fixture("AppUpdateService.cs");
        var apply = TestSource.MethodBody(upd, "public async Task<UpdateApplyOutcome> ApplyAsync");
        Assert.Contains("WaitForDownloadAsync", apply, StringComparison.Ordinal);
        Assert.Contains("ownsDownload", apply, StringComparison.Ordinal);
        var check = TestSource.MethodBody(upd, "private async Task<UpdateCheckOutcome> CheckCoreAsync");
        Assert.Contains("ContinueWith", check, StringComparison.Ordinal);
        Assert.Contains("OnlyOnFaulted", check, StringComparison.Ordinal);
    }

    [Fact]
    public void Candidates_include_gh_proxy_family()
    {
        var url = "https://github.com/vce27/Glance/releases/download/v0.0.39/Glance-0.0.39-full.nupkg";
        var list = GitHubDownloadUrls.Candidates(url);
        Assert.Contains(list, u => u.StartsWith("https://gh-proxy.com/", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(list, u => u.StartsWith("https://mirror.ghproxy.com/", StringComparison.OrdinalIgnoreCase));
    }
}
