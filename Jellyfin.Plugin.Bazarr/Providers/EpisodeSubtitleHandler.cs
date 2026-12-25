using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Bazarr.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Bazarr.Providers;

/// <summary>
/// Handles episode subtitle search operations.
/// </summary>
public class EpisodeSubtitleHandler
{
    private readonly ILogger<EpisodeSubtitleHandler> _logger;
    private readonly IBazarrService _bazarrService;

    /// <summary>
    /// Initializes a new instance of the <see cref="EpisodeSubtitleHandler"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="bazarrService">The Bazarr service.</param>
    public EpisodeSubtitleHandler(
        ILogger<EpisodeSubtitleHandler> logger,
        IBazarrService bazarrService)
    {
        _logger = logger;
        _bazarrService = bazarrService;
    }

    /// <summary>
    /// Searches for episode subtitles.
    /// </summary>
    /// <param name="request">Jellyfin's search request.</param>
    /// <param name="item">The episode in the library, if found.</param>
    /// <param name="timeoutSeconds">The search timeout in seconds.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A list of remote subtitle info.</returns>
    public async Task<IEnumerable<RemoteSubtitleInfo>> SearchAsync(SubtitleSearchRequest request, BaseItem? item, int timeoutSeconds, CancellationToken cancellationToken)
    {
        var id = await FindSonarrEpisodeIdAsync(
            request.ProviderIds,
            request.SeriesName,
            request.ParentIndexNumber,
            request.IndexNumber,
            (item as Episode)?.Series,
            cancellationToken).ConfigureAwait(false);
        if (id is not { } sonarrEpisodeId)
        {
            _logger.LogWarning(
                "Episode not found in Bazarr: {Series} S{Season}E{Episode}",
                request.SeriesName,
                request.ParentIndexNumber,
                request.IndexNumber);
            return [];
        }

        var language = SubtitleLanguageHelper.GetLanguageCode(request.Language, request.TwoLetterISOLanguageName);
        var result = await _bazarrService.SearchEpisodeSubtitlesAsync(sonarrEpisodeId, language, timeoutSeconds, cancellationToken).ConfigureAwait(false);

        return SubtitleRows.Create(_logger, "episode", sonarrEpisodeId, item, result, language);
    }

    /// <summary>
    /// Finds the episode in Bazarr, with the most reliable key first.
    /// </summary>
    /// <param name="episodeIds">The provider IDs of the episode.</param>
    /// <param name="seriesName">The name of the series, which may be localized.</param>
    /// <param name="seasonNumber">The season number.</param>
    /// <param name="episodeNumber">The episode number.</param>
    /// <param name="series">The series in the library, if found.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The Sonarr ID of the episode if found, null otherwise.</returns>
    public async Task<int?> FindSonarrEpisodeIdAsync(
        Dictionary<string, string> episodeIds,
        string? seriesName,
        int? seasonNumber,
        int? episodeNumber,
        Series? series,
        CancellationToken cancellationToken)
    {
        if (seasonNumber is not { } season || episodeNumber is not { } episode)
        {
            return null;
        }

        return await ByTvdbAsync(series?.ProviderIds).ConfigureAwait(false)
            ?? await ByImdbAsync(series?.ProviderIds).ConfigureAwait(false)
            // Bazarr only stores series IDs, so the episode's own IDs rarely match
            ?? await ByTvdbAsync(episodeIds).ConfigureAwait(false)
            ?? await ByImdbAsync(episodeIds).ConfigureAwait(false)
            // The original title is not localized. The localized one may match one of Bazarr's alternative titles
            ?? await ByTitleAsync(series?.OriginalTitle).ConfigureAwait(false)
            ?? await ByTitleAsync(seriesName).ConfigureAwait(false);

        async Task<int?> ByTvdbAsync(Dictionary<string, string>? ids)
            => ids?.TryGetValue("Tvdb", out var id) == true && int.TryParse(id, out var tvdbId)
                ? await _bazarrService.FindSonarrEpisodeIdAsync(tvdbId, season, episode, cancellationToken).ConfigureAwait(false)
                : null;

        async Task<int?> ByImdbAsync(Dictionary<string, string>? ids)
            => ids?.TryGetValue("Imdb", out var imdbId) == true && !string.IsNullOrEmpty(imdbId)
                ? await _bazarrService.FindSonarrEpisodeIdByImdbAsync(imdbId, season, episode, cancellationToken).ConfigureAwait(false)
                : null;

        async Task<int?> ByTitleAsync(string? title)
            => string.IsNullOrEmpty(title)
                ? null
                : await _bazarrService.FindSonarrEpisodeIdByTitleAsync(title, season, episode, cancellationToken).ConfigureAwait(false);
    }
}
