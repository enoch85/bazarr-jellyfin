using System;
using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Bazarr.Api.Models;
using Jellyfin.Plugin.Bazarr.Providers;
using Jellyfin.Plugin.Bazarr.Services;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Bazarr.Api;

/// <summary>
/// Controller for Bazarr subtitle operations.
/// </summary>
[ApiController]
[Route("Bazarr")]
[Authorize(Policy = Policies.SubtitleManagement)]
[Produces(MediaTypeNames.Application.Json)]
public class BazarrController : ControllerBase
{
    private readonly IBazarrService _bazarrService;
    private readonly EpisodeSubtitleHandler _episodeHandler;
    private readonly ILibraryManager _libraryManager;
    private readonly IAuthorizationContext _authorizationContext;
    private readonly ILogger<BazarrController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="BazarrController"/> class.
    /// </summary>
    /// <param name="bazarrService">Instance of <see cref="IBazarrService"/>.</param>
    /// <param name="episodeHandler">Instance of <see cref="EpisodeSubtitleHandler"/>.</param>
    /// <param name="libraryManager">Instance of <see cref="ILibraryManager"/>.</param>
    /// <param name="authorizationContext">Instance of <see cref="IAuthorizationContext"/>.</param>
    /// <param name="logger">Instance of <see cref="ILogger{BazarrController}"/>.</param>
    public BazarrController(
        IBazarrService bazarrService,
        EpisodeSubtitleHandler episodeHandler,
        ILibraryManager libraryManager,
        IAuthorizationContext authorizationContext,
        ILogger<BazarrController> logger)
    {
        _bazarrService = bazarrService;
        _episodeHandler = episodeHandler;
        _libraryManager = libraryManager;
        _authorizationContext = authorizationContext;
        _logger = logger;
    }

    /// <summary>
    /// Search for subtitles for a Jellyfin item.
    /// </summary>
    /// <param name="itemId">The Jellyfin item ID.</param>
    /// <param name="language">The language code (default: en).</param>
    /// <response code="200">Subtitles found.</response>
    /// <response code="404">Item not found or not in Bazarr.</response>
    /// <returns>A <see cref="SubtitleSearchResult"/> for both movies and episodes.</returns>
    [HttpGet("Search/{itemId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> SearchSubtitles(
        [FromRoute, Required] Guid itemId,
        [FromQuery] string language = "en")
    {
        var item = await FindItemAsync(itemId).ConfigureAwait(false);
        if (item == null)
        {
            return NotFound("Item not found");
        }

        // Handle Movie
        if (item is Movie movie)
        {
            var radarrId = await ResolveRadarrIdAsync(movie).ConfigureAwait(false);
            if (radarrId == null)
            {
                return NotFound("Movie not found in Bazarr. Is it in Radarr?");
            }

            _logger.LogInformation("Searching subtitles for movie {Title} (radarrId: {RadarrId})", movie.Name, radarrId);
            return Ok(await _bazarrService.SearchMovieSubtitlesAsync(radarrId.Value, language).ConfigureAwait(false));
        }

        // Handle Episode
        if (item is Episode episode)
        {
            var sonarrEpisodeId = await ResolveSonarrEpisodeIdAsync(episode).ConfigureAwait(false);
            if (sonarrEpisodeId == null)
            {
                return NotFound("Episode not found in Bazarr. Is it in Sonarr?");
            }

            _logger.LogInformation(
                "Searching subtitles for {Series} S{Season:D2}E{Episode:D2} (sonarrEpisodeId: {SonarrEpisodeId})",
                episode.SeriesName,
                episode.ParentIndexNumber,
                episode.IndexNumber,
                sonarrEpisodeId);

            return Ok(await _bazarrService.SearchEpisodeSubtitlesAsync(sonarrEpisodeId.Value, language).ConfigureAwait(false));
        }

        return BadRequest("Item must be a movie or episode");
    }

    /// <summary>
    /// Download a subtitle for a Jellyfin item.
    /// </summary>
    /// <param name="itemId">The Jellyfin item ID.</param>
    /// <param name="request">The download request.</param>
    /// <response code="200">Subtitle downloaded successfully.</response>
    /// <response code="404">Item not found or not in Bazarr.</response>
    /// <response code="500">Download failed.</response>
    /// <returns>Success status.</returns>
    [HttpPost("Download/{itemId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult> DownloadSubtitle(
        [FromRoute, Required] Guid itemId,
        [FromBody, Required] DownloadRequest request)
    {
        var item = await FindItemAsync(itemId).ConfigureAwait(false);
        if (item == null)
        {
            return NotFound("Item not found");
        }

        bool success;

        // Handle Movie
        if (item is Movie movie)
        {
            var radarrId = await ResolveRadarrIdAsync(movie).ConfigureAwait(false);
            if (radarrId == null)
            {
                return NotFound("Movie not found in Bazarr. Is it in Radarr?");
            }

            request.RadarrId = radarrId.Value;
            _logger.LogInformation("Downloading subtitle for movie {Title}", movie.Name);
            success = await _bazarrService.DownloadMovieSubtitleAsync(request).ConfigureAwait(false);
        }
        else if (item is Episode episode)
        {
            var sonarrEpisodeId = await ResolveSonarrEpisodeIdAsync(episode).ConfigureAwait(false);
            if (sonarrEpisodeId == null)
            {
                return NotFound("Episode not found in Bazarr. Is it in Sonarr?");
            }

            request.SonarrEpisodeId = sonarrEpisodeId.Value;
            request.SonarrSeriesId = await _bazarrService.GetSeriesIdByEpisodeIdAsync(sonarrEpisodeId.Value).ConfigureAwait(false);
            _logger.LogInformation(
                "Downloading subtitle for {Series} S{Season:D2}E{Episode:D2}",
                episode.SeriesName,
                episode.ParentIndexNumber,
                episode.IndexNumber);
            success = await _bazarrService.DownloadEpisodeSubtitleAsync(request).ConfigureAwait(false);
        }
        else
        {
            return BadRequest("Item must be a movie or episode");
        }

        if (!success)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, "Failed to download subtitle");
        }

        _logger.LogInformation("Subtitle downloaded for {Name}", item.Name);
        return Ok(new { success = true, message = "Subtitle downloaded" });
    }

    /// <summary>
    /// Test the connection to Bazarr.
    /// </summary>
    /// <response code="200">Connection test result.</response>
    /// <returns>The connection test result.</returns>
    [HttpPost("TestConnection")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<ConnectionTestResult>> TestConnection()
    {
        _logger.LogInformation("Testing Bazarr connection");
        var result = await _bazarrService.TestConnectionAsync().ConfigureAwait(false);
        return Ok(result);
    }

    /// <summary>
    /// Get available languages from Bazarr.
    /// </summary>
    /// <response code="200">List of available languages.</response>
    /// <returns>The list of available languages.</returns>
    [HttpGet("Languages")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult> GetLanguages()
    {
        var languages = await _bazarrService.GetLanguagesAsync().ConfigureAwait(false);
        return Ok(languages);
    }

    private async Task<BaseItem?> FindItemAsync(Guid itemId)
    {
        // Null when the user has no access to the item, as in Jellyfin's own subtitle endpoints
        var authorization = await _authorizationContext.GetAuthorizationInfo(HttpContext).ConfigureAwait(false);
        return _libraryManager.GetItemById<BaseItem>(itemId, authorization.UserId);
    }

    private async Task<int?> ResolveRadarrIdAsync(Movie movie)
    {
        // Bazarr's /api/movies response only exposes imdbId - there is no TMDB ID to match on
        if (movie.ProviderIds.TryGetValue("Imdb", out var imdbId) && !string.IsNullOrEmpty(imdbId))
        {
            return await _bazarrService.FindRadarrIdByImdbAsync(imdbId).ConfigureAwait(false);
        }

        return null;
    }

    private Task<int?> ResolveSonarrEpisodeIdAsync(Episode episode) => _episodeHandler.FindSonarrEpisodeIdAsync(
        episode.ProviderIds,
        episode.SeriesName,
        episode.ParentIndexNumber,
        episode.IndexNumber,
        episode.Series,
        CancellationToken.None);
}
