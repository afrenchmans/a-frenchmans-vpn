using System.Net;
using System.Net.Http;
using VpnClient.UI.Services;

namespace VpnClient.Stage6.Tests;

public sealed class UpdateCheckerTests
{
    [Fact]
    public void ParseEvaluatesLatestReleaseFromGitHubJson()
    {
        const string json = """
            {"tag_name":"v1.0.13","html_url":"https://github.com/afrenchmans/a-frenchmans-vpn/releases/tag/v1.0.13"}
            """;

        var result = UpdateChecker.Parse(json, "1.0.12");

        Assert.True(result.Succeeded);
        Assert.True(result.IsUpdateAvailable);
        Assert.Equal("1.0.12", result.CurrentVersion);
        Assert.Equal("1.0.13", result.LatestVersion);
        Assert.Equal("https://github.com/afrenchmans/a-frenchmans-vpn/releases/tag/v1.0.13", result.ReleaseUrl);
        Assert.Null(result.Error);
    }

    [Fact]
    public void ParseHandlesSameOlderAndAliasedReleaseTags()
    {
        var same = UpdateChecker.Parse("""{"tag_name":"v1.0.12"}""", "1.0.12");
        Assert.True(same.Succeeded);
        Assert.False(same.IsUpdateAvailable);
        Assert.Equal(UpdateChecker.ReleasesUrl, same.ReleaseUrl);

        var older = UpdateChecker.Parse("""{"name":"v1.0.11","html_url":"  https://example.com/release  "}""", "1.0.12");
        Assert.True(older.Succeeded);
        Assert.False(older.IsUpdateAvailable);
        Assert.Equal("1.0.11", older.LatestVersion);
        Assert.Equal("https://example.com/release", older.ReleaseUrl);
    }

    [Fact]
    public void ParseReturnsFailureForEmptyMalformedOrTaglessJson()
    {
        var empty = UpdateChecker.Parse("   ", "1.0.12");
        Assert.False(empty.Succeeded);
        Assert.Equal("Empty response.", empty.Error);
        Assert.False(empty.IsUpdateAvailable);

        var tagless = UpdateChecker.Parse("""{"html_url":"https://example.com"}""", "1.0.12");
        Assert.False(tagless.Succeeded);
        Assert.Equal("Release tag is missing.", tagless.Error);

        var malformed = UpdateChecker.Parse("not-json", "1.0.12");
        Assert.False(malformed.Succeeded);
        Assert.False(malformed.IsUpdateAvailable);
        Assert.False(string.IsNullOrWhiteSpace(malformed.Error));
    }

    [Fact]
    public void VersionNormalizationAndComparisonIgnorePrefixAndSuffix()
    {
        Assert.Equal("1.0.12", UpdateChecker.NormalizeVersion("  v1.0.12-beta+build  "));
        Assert.Equal("2.3.4", UpdateChecker.NormalizeVersion("V2.3.4"));
        Assert.Equal(string.Empty, UpdateChecker.NormalizeVersion(null));

        Assert.True(UpdateChecker.CompareReleaseVersions("v1.0.13", "1.0.12") > 0);
        Assert.Equal(0, UpdateChecker.CompareReleaseVersions("1.0.12", "v1.0.12-beta"));
        Assert.True(UpdateChecker.CompareReleaseVersions("1.0.9", "1.0.12") < 0);
        Assert.Equal(0, UpdateChecker.CompareReleaseVersions("garbage", "1.0.12"));
    }

    [Fact]
    public void EvaluateRejectsInvalidVersionsAndFallsBackToReleasesPage()
    {
        var invalidCurrent = UpdateChecker.Evaluate("dev", "v1.0.13", null);
        Assert.False(invalidCurrent.Succeeded);
        Assert.Equal("Invalid current version.", invalidCurrent.Error);

        var invalidLatest = UpdateChecker.Evaluate("1.0.12", null, null);
        Assert.False(invalidLatest.Succeeded);
        Assert.Equal("Invalid release tag.", invalidLatest.Error);

        var fallback = UpdateChecker.Evaluate("1.0.12", "v1.0.13", null);
        Assert.True(fallback.Succeeded);
        Assert.True(fallback.IsUpdateAvailable);
        Assert.Equal(UpdateChecker.ReleasesUrl, fallback.ReleaseUrl);
    }

    [Fact]
    public async Task CheckAsyncReturnsParsedResultForSuccessfulResponse()
    {
        using var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"tag_name":"v1.0.13","html_url":"https://example.com/r"}"""),
        }));
        using var httpClient = new HttpClient(handler);
        var checker = new UpdateChecker(httpClient, new Uri("https://example.test/latest"));

        var result = await checker.CheckAsync("1.0.12");

        Assert.True(result.Succeeded);
        Assert.True(result.IsUpdateAvailable);
        Assert.Equal("1.0.13", result.LatestVersion);
        Assert.Equal("https://example.com/r", result.ReleaseUrl);
    }

    [Fact]
    public async Task CheckAsyncReportsHttpFailureAndCancellation()
    {
        using var errorHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        using var errorClient = new HttpClient(errorHandler);
        var failingChecker = new UpdateChecker(errorClient, new Uri("https://example.test/latest"));

        var failed = await failingChecker.CheckAsync("1.0.12");
        Assert.False(failed.Succeeded);
        Assert.False(failed.IsUpdateAvailable);
        Assert.Equal("HTTP 500", failed.Error);

        using var cancelHandler = new StubHttpMessageHandler((_, token) =>
        {
            token.ThrowIfCancellationRequested();
            throw new HttpRequestException("unreachable");
        });
        using var cancelClient = new HttpClient(cancelHandler);
        var cancelChecker = new UpdateChecker(cancelClient, new Uri("https://example.test/latest"));
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var canceled = await cancelChecker.CheckAsync("1.0.12", cancellation.Token);
        Assert.False(canceled.Succeeded);
        Assert.Equal(string.Empty, canceled.Error);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }
}
