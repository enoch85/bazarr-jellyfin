using Jellyfin.Plugin.Bazarr.Services;
using Jellyfin.Plugin.Bazarr.Tests.Helpers;

namespace Jellyfin.Plugin.Bazarr.Tests;

/// <summary>
/// The requests sent to Bazarr.
/// </summary>
public class BazarrServiceRequestTests : BazarrServiceTest
{
    [Fact]
    public async Task Requests_IncludeApiKeyHeader()
    {
        QueueJson("""{ "data": [] }""");

        await Service.GetMoviesAsync(Token);

        Assert.Equal(["test-api-key"], Assert.Single(Bazarr.Requests).Headers.GetValues("X-API-KEY"));
    }

    [Fact]
    public Task GetMoviesAsync_CallsCorrectEndpoint()
        => AssertGetAsync(s => s.GetMoviesAsync(Token), "/api/movies");

    [Fact]
    public Task GetSeriesAsync_CallsCorrectEndpoint()
        => AssertGetAsync(s => s.GetSeriesAsync(Token), "/api/series");

    [Fact]
    public Task GetEpisodesAsync_CallsCorrectEndpoint()
        => AssertGetAsync(s => s.GetEpisodesAsync(42, Token), "/api/episodes?seriesid[]=42");

    [Fact]
    public Task GetLanguagesAsync_CallsCorrectEndpoint()
        => AssertGetAsync(s => s.GetLanguagesAsync(), "/api/system/languages", "[]");

    [Fact]
    public Task SearchMovieSubtitlesAsync_CallsCorrectEndpoint()
        => AssertGetAsync(s => s.SearchMovieSubtitlesAsync(123, "en", cancellationToken: Token), "/api/providers/movies?radarrid=123");

    [Fact]
    public Task SearchEpisodeSubtitlesAsync_CallsCorrectEndpoint()
        => AssertGetAsync(s => s.SearchEpisodeSubtitlesAsync(456, "en", cancellationToken: Token), "/api/providers/episodes?episodeid=456");

    private async Task AssertGetAsync(Func<BazarrService, Task> call, string expected, string json = """{ "data": [] }""")
    {
        QueueJson(json);

        await call(Service);

        var request = Assert.Single(Bazarr.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("http://bazarr.test:6767" + expected, request.RequestUri?.ToString());
    }
}
