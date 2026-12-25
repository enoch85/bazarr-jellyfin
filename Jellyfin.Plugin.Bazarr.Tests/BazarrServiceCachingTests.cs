using Jellyfin.Plugin.Bazarr.Tests.Helpers;

namespace Jellyfin.Plugin.Bazarr.Tests;

/// <summary>
/// Which calls reach Bazarr: the lists are cached, a running search is shared, and a finished one is asked again.
/// </summary>
public class BazarrServiceCachingTests : BazarrServiceTest
{
    [Fact]
    public async Task GetMoviesAsync_SecondCall_UsesCache()
    {
        QueueJson("""{ "data": [{ "radarrId": 1, "title": "Test" }] }""");

        var first = await Service.GetMoviesAsync(Token);
        var second = await Service.GetMoviesAsync(Token);

        Assert.Single(Bazarr.Requests);
        Assert.Equal(1, Assert.Single(first).RadarrId);
        Assert.Equal(1, Assert.Single(second).RadarrId);
    }

    [Fact]
    public async Task GetSeriesAsync_SecondCall_UsesCache()
    {
        QueueJson("""{ "data": [{ "sonarrSeriesId": 1, "title": "Test", "tvdbId": 123 }] }""");

        var first = await Service.GetSeriesAsync(Token);
        var second = await Service.GetSeriesAsync(Token);

        Assert.Single(Bazarr.Requests);
        Assert.Single(first);
        Assert.Single(second);
    }

    [Fact]
    public async Task GetEpisodesAsync_CachesEachSeriesSeparately()
    {
        QueueJson("""{ "data": [{ "sonarrEpisodeId": 1, "sonarrSeriesId": 10, "season": 1, "episode": 1 }] }""");
        QueueJson("""{ "data": [{ "sonarrEpisodeId": 100, "sonarrSeriesId": 20, "season": 1, "episode": 1 }] }""");

        var first = await Service.GetEpisodesAsync(10, Token);
        var other = await Service.GetEpisodesAsync(20, Token);
        var second = await Service.GetEpisodesAsync(10, Token);

        Assert.Equal(2, Bazarr.Requests.Count);
        Assert.Equal(1, Assert.Single(first).SonarrEpisodeId);
        Assert.Equal(100, Assert.Single(other).SonarrEpisodeId);
        Assert.Equal(1, Assert.Single(second).SonarrEpisodeId);
    }

    /// <summary>
    /// Without its own timeout, a second viewer would wait until Bazarr is done, up to HttpClient's 20 minutes.
    /// </summary>
    [Fact]
    public async Task SearchMovieSubtitlesAsync_JoiningInFlightSearch_HonoursTimeoutAndReusesSearch()
    {
        Bazarr.ResponseDelay = TimeSpan.FromSeconds(5);
        QueueJson("""{ "data": [] }""");

        var results = await Task.WhenAll(
            Service.SearchMovieSubtitlesAsync(1, "en", 1, Token),
            Service.SearchMovieSubtitlesAsync(1, "en", 1, Token));

        Assert.All(results, r => Assert.True(r.SearchInProgress));
        Assert.Single(Bazarr.Requests);
    }

    /// <summary>
    /// An earlier answer, even an empty one, must not hide newer results.
    /// </summary>
    [Fact]
    public async Task SearchMovieSubtitlesAsync_EverySearchAsksBazarr()
    {
        QueueJson("""{ "data": [] }""");
        QueueJson("""{ "data": [{ "provider": "p", "subtitle": "s", "language": "en" }] }""");

        await Service.SearchMovieSubtitlesAsync(1, "en", 25, Token);
        var second = await Service.SearchMovieSubtitlesAsync(1, "en", 25, Token);

        Assert.Equal(2, Bazarr.Requests.Count);
        Assert.Single(second.Subtitles);
    }

    [Fact]
    public async Task SearchMovieSubtitlesAsync_SearchThatOutranTheTimeout_HandsItsResultsToTheNextSearchOnce()
    {
        Bazarr.ResponseDelay = TimeSpan.FromSeconds(2);
        QueueJson("""{ "data": [{ "language": "en" }, { "language": "sv" }] }""");
        QueueJson("""{ "data": [] }""");

        var first = await Service.SearchMovieSubtitlesAsync(1, "en", 1, Token);
        await Task.Delay(TimeSpan.FromSeconds(2), Token);
        var second = await Service.SearchMovieSubtitlesAsync(1, "sv", 1, Token);
        var third = await Service.SearchMovieSubtitlesAsync(1, "en", 0, Token);

        Assert.True(first.SearchInProgress);
        Assert.Equal("sv", Assert.Single(second.Subtitles).Language);
        Assert.Empty(third.Subtitles);
        Assert.Equal(2, Bazarr.Requests.Count);
    }
}
