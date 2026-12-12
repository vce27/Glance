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
    public void Source_contract_download_uses_mirrors_and_range()
    {
        var dl = TestSource.Fixture("MultiThreadFileDownloader.cs");
        Assert.Contains("GitHubDownloadUrls.Candidates", dl, StringComparison.Ordinal);
        Assert.Contains("PickDownloadUrlsAsync", dl, StringComparison.Ordinal);
        Assert.Contains("RangeHeaderValue", dl, StringComparison.Ordinal);
        Assert.Contains("server ignored Range", dl, StringComparison.Ordinal);

        var upd = TestSource.Fixture("AppUpdateService.cs");
        Assert.Contains("GitHubDownloadUrls.Candidates", upd, StringComparison.Ordinal);
    }
}
