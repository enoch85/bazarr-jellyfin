using Jellyfin.Plugin.Bazarr.Tests.Helpers;

namespace Jellyfin.Plugin.Bazarr.Tests;

/// <summary>
/// The lookups from IMDB and TVDB IDs to Radarr and Sonarr IDs. A wrong match downloads another item's subtitle.
/// </summary>
public class BazarrServiceIdLookupTests : BazarrServiceTest
{
    private const string Series = """
        {
            "data": [
                { "sonarrSeriesId": 10, "title": "Test Show A", "tvdbId": 1010, "imdbId": "tt90000010" },
                { "sonarrSeriesId": 20, "title": "Test Show B", "tvdbId": 2020 },
                { "sonarrSeriesId": 30, "title": "Test Show C", "tvdbId": 3030, "imdbId": "tt90000030" }
            ]
        }
        """;

    private const string Episodes = """
        {
            "data": [
                { "sonarrEpisodeId": 101, "season": 1, "episode": 1 },
                { "sonarrEpisodeId": 102, "season": 1, "episode": 2 },
                { "sonarrEpisodeId": 201, "season": 2, "episode": 1 },
                { "sonarrEpisodeId": 204, "season": 2, "episode": 4 }
            ]
        }
        """;

    [Theory]
    [InlineData("tt9000002", 2)]
    [InlineData("TT9000002", 2)]
    [InlineData("tt900", null)]
    public async Task FindRadarrIdByImdbAsync_MatchesTheWholeIdInAnyCase(string imdbId, int? expected)
    {
        QueueJson("""
            {
                "data": [
                    { "radarrId": 1, "title": "Test Movie A", "imdbId": "tt9000001" },
                    { "radarrId": 2, "title": "Test Movie B", "imdbId": "tt9000002" }
                ]
            }
            """);

        Assert.Equal(expected, await Service.FindRadarrIdByImdbAsync(imdbId, Token));
    }

    [Theory]
    [InlineData(1, 2, 102)]
    [InlineData(2, 1, 201)]
    [InlineData(2, 2, null)]
    [InlineData(0, 1, null)]
    public async Task FindSonarrEpisodeIdAsync_MatchesSeasonAndEpisode(int season, int episode, int? expected)
    {
        QueueJson(Series);
        QueueJson(Episodes);

        Assert.Equal(expected, await Service.FindSonarrEpisodeIdAsync(2020, season, episode, Token));
        Assert.Equal("/api/episodes?seriesid[]=20", Bazarr.Requests[1].RequestUri?.PathAndQuery);
    }

    [Fact]
    public async Task FindSonarrEpisodeIdAsync_WhenSeriesNotFound_ReturnsNullWithoutEpisodeCall()
    {
        QueueJson(Series);

        Assert.Null(await Service.FindSonarrEpisodeIdAsync(4040, 1, 1, Token));
        Assert.Single(Bazarr.Requests);
    }

    [Theory]
    [InlineData("tt90000030")]
    [InlineData("TT90000030")]
    public async Task FindSonarrEpisodeIdByImdbAsync_MatchesInAnyCase(string imdbId)
    {
        QueueJson(Series);
        QueueJson(Episodes);

        Assert.Equal(204, await Service.FindSonarrEpisodeIdByImdbAsync(imdbId, 2, 4, Token));
        Assert.Equal("/api/episodes?seriesid[]=30", Bazarr.Requests[1].RequestUri?.PathAndQuery);
    }

    [Fact]
    public async Task FindSonarrEpisodeIdByImdbAsync_WhenSeriesNotFound_ReturnsNullWithoutEpisodeCall()
    {
        QueueJson(Series);

        Assert.Null(await Service.FindSonarrEpisodeIdByImdbAsync("tt90000040", 1, 1, Token));
        Assert.Single(Bazarr.Requests);
    }

    /// <summary>
    /// Walking every series' episodes instead took minutes on large libraries.
    /// </summary>
    [Fact]
    public async Task GetSeriesIdByEpisodeIdAsync_UsesSingleEpisodeRequest()
    {
        QueueJson("""{ "data": [{ "sonarrEpisodeId": 202, "sonarrSeriesId": 20, "season": 1, "episode": 2 }] }""");

        Assert.Equal(20, await Service.GetSeriesIdByEpisodeIdAsync(202, Token));
        Assert.Equal("/api/episodes?episodeid[]=202", Assert.Single(Bazarr.Requests).RequestUri?.PathAndQuery);
    }

    [Fact]
    public async Task GetSeriesIdByEpisodeIdAsync_WhenEpisodeNotFound_Throws()
    {
        QueueJson("""{ "data": [] }""");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Service.GetSeriesIdByEpisodeIdAsync(999, Token));
        Assert.Single(Bazarr.Requests);
    }
}
