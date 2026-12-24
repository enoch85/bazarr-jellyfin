using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Bazarr.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Bazarr.Providers;

/// <summary>
/// Handles movie subtitle search operations.
/// </summary>
public class MovieSubtitleHandler
{
    private readonly ILogger<MovieSubtitleHandler> _logger;
    private readonly IBazarrService _bazarrService;

    /// <summary>
    /// Initializes a new instance of the <see cref="MovieSubtitleHandler"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="bazarrService">The Bazarr service.</param>
    public MovieSubtitleHandler(
        ILogger<MovieSubtitleHandler> logger,
        IBazarrService bazarrService)
    {
        _logger = logger;
        _bazarrService = bazarrService;
    }

    /// <summary>
    /// Searches for movie subtitles.
    /// </summary>
    /// <param name="request">Jellyfin's search request.</param>
    /// <param name="item">The movie in the library, if found.</param>
    /// <param name="timeoutSeconds">The search timeout in seconds.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A list of remote subtitle info.</returns>
    public async Task<IEnumerable<RemoteSubtitleInfo>> SearchAsync(SubtitleSearchRequest request, BaseItem? item, int timeoutSeconds, CancellationToken cancellationToken)
    {
        if (await FindRadarrIdAsync(request.ProviderIds, cancellationToken).ConfigureAwait(false) is not { } radarrId)
        {
            _logger.LogWarning("Movie not found in Bazarr (needs an IMDB ID in Jellyfin and Radarr): {Name}", request.Name);
            return [];
        }

        var language = SubtitleLanguageHelper.GetLanguageCode(request.Language, request.TwoLetterISOLanguageName);
        var result = await _bazarrService.SearchMovieSubtitlesAsync(radarrId, language, timeoutSeconds, cancellationToken).ConfigureAwait(false);

        return SubtitleRows.Create(_logger, "movie", radarrId, item, result, language);
    }

    private async Task<int?> FindRadarrIdAsync(Dictionary<string, string> providerIds, CancellationToken cancellationToken)
        // Bazarr's /api/movies response only exposes imdbId - there is no TMDB ID to match on
        => providerIds.TryGetValue("Imdb", out var imdbId) && !string.IsNullOrEmpty(imdbId)
            ? await _bazarrService.FindRadarrIdByImdbAsync(imdbId, cancellationToken).ConfigureAwait(false)
            : null;
}
