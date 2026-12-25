using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Bazarr.Api.Models;
using Jellyfin.Plugin.Bazarr.Providers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Bazarr.Services;

/// <summary>
/// Service for communicating with Bazarr API.
/// </summary>
public class BazarrService : IBazarrService
{
    // Jellyfin's whole server shares the memory cache
    private const string CacheKeyPrefix = "bazarr:";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SearchResultCacheDuration = TimeSpan.FromHours(1);

    private readonly HttpClient _httpClient;
    private readonly IMemoryCache _cache;
    private readonly ILogger<BazarrService> _logger;
    private readonly IBazarrConfigProvider _configProvider;

    // Track in-flight search requests to avoid duplicate Bazarr API calls, keyed by request path
    private readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlyList<SubtitleOption>>>> _inFlightSearches = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="BazarrService"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="cache">The memory cache.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="configProvider">The configuration provider.</param>
    public BazarrService(HttpClient httpClient, IMemoryCache cache, ILogger<BazarrService> logger, IBazarrConfigProvider configProvider)
    {
        _httpClient = httpClient;
        _cache = cache;
        _logger = logger;
        _configProvider = configProvider;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<BazarrMovie>> GetMoviesAsync(CancellationToken cancellationToken = default)
        => GetCachedAsync<BazarrMovie>("/api/movies", "movies", cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<BazarrSeries>> GetSeriesAsync(CancellationToken cancellationToken = default)
        => GetCachedAsync<BazarrSeries>("/api/series", "series", cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<BazarrEpisode>> GetEpisodesAsync(int sonarrSeriesId, CancellationToken cancellationToken = default)
        => GetCachedAsync<BazarrEpisode>($"/api/episodes?seriesid[]={sonarrSeriesId}", $"episodes for series {sonarrSeriesId}", cancellationToken);

    private async Task<IReadOnlyList<T>> GetCachedAsync<T>(string path, string description, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(CacheKeyPrefix + path, out IReadOnlyList<T>? cached) && cached != null)
        {
            return cached;
        }

        _logger.LogInformation("Fetching {Items} from Bazarr", description);
        var items = await GetDataAsync<T>(path, cancellationToken).ConfigureAwait(false);
        _cache.Set(CacheKeyPrefix + path, items, CacheDuration);
        _logger.LogInformation("Cached {Count} {Items} from Bazarr", items.Count, description);

        return items;
    }

    private async Task<IReadOnlyList<T>> GetDataAsync<T>(string path, CancellationToken cancellationToken)
        => (await GetAsync<BazarrResponse<T>>(path, cancellationToken).ConfigureAwait(false))?.Data ?? [];

    private async Task<T?> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, path);
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await ValidateResponseAsync(response, path).ConfigureAwait(false);

        return await response.Content.ReadFromJsonAsync<T>(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int?> FindRadarrIdByImdbAsync(string imdbId, CancellationToken cancellationToken = default)
    {
        var movies = await GetMoviesAsync(cancellationToken).ConfigureAwait(false);
        var movie = movies.FirstOrDefault(m => string.Equals(m.ImdbId, imdbId, StringComparison.OrdinalIgnoreCase));

        if (movie != null)
        {
            _logger.LogDebug("Found Radarr ID {RadarrId} for IMDB ID {ImdbId}", movie.RadarrId, imdbId);
        }
        else
        {
            _logger.LogDebug("No movie found in Bazarr for IMDB ID {ImdbId}", imdbId);
        }

        return movie?.RadarrId;
    }

    /// <inheritdoc />
    public async Task<int?> FindSonarrEpisodeIdAsync(int tvdbId, int season, int episode, CancellationToken cancellationToken = default)
    {
        var series = await GetSeriesAsync(cancellationToken).ConfigureAwait(false);
        var show = series.FirstOrDefault(s => s.TvdbId == tvdbId);

        if (show == null)
        {
            _logger.LogWarning("No series found in Bazarr for TVDB ID {TvdbId}", tvdbId);
            return null;
        }

        _logger.LogDebug("Found series {Title} (SonarrSeriesId={SonarrSeriesId}) for TVDB ID {TvdbId}", show.Title, show.SonarrSeriesId, tvdbId);

        return await FindEpisodeIdAsync(show, season, episode, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int?> FindSonarrEpisodeIdByImdbAsync(string imdbId, int season, int episode, CancellationToken cancellationToken = default)
    {
        var series = await GetSeriesAsync(cancellationToken).ConfigureAwait(false);
        var show = series.FirstOrDefault(s => string.Equals(s.ImdbId, imdbId, StringComparison.OrdinalIgnoreCase));

        if (show == null)
        {
            _logger.LogDebug("No series found in Bazarr for IMDB ID {ImdbId}", imdbId);
            return null;
        }

        _logger.LogDebug(
            "Found series '{Title}' (SonarrSeriesId={SonarrSeriesId}) for IMDB ID {ImdbId}",
            show.Title,
            show.SonarrSeriesId,
            imdbId);

        return await FindEpisodeIdAsync(show, season, episode, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int?> FindSonarrEpisodeIdByTitleAsync(string seriesTitle, int season, int episode, CancellationToken cancellationToken = default)
    {
        var series = await GetSeriesAsync(cancellationToken).ConfigureAwait(false);
        var normalizedTitle = NormalizeTitle(seriesTitle);

        var show = series.FirstOrDefault(s => string.Equals(s.Title, seriesTitle, StringComparison.OrdinalIgnoreCase))
            // Part of the title, for cases like "Landman" vs "Landman (2024)"
            ?? series.FirstOrDefault(s => ContainsEither(s.Title, seriesTitle))
            // Leetspeak, like PLUR1BUS vs Pluribus
            ?? series.FirstOrDefault(s => string.Equals(NormalizeTitle(s.Title), normalizedTitle, StringComparison.OrdinalIgnoreCase))
            // Alternative titles include the translated ones from Sonarr/TVDB
            ?? series.FirstOrDefault(s => s.AlternativeTitles?.Any(alt => string.Equals(alt, seriesTitle, StringComparison.OrdinalIgnoreCase)) == true)
            ?? series.FirstOrDefault(s => s.AlternativeTitles?.Any(alt => ContainsEither(alt, seriesTitle)) == true);

        if (show == null)
        {
            _logger.LogWarning(
                "No series found in Bazarr matching title '{Title}'. Available series: {Series}",
                seriesTitle,
                string.Join(", ", series.Select(s => s.Title)));
            return null;
        }

        _logger.LogInformation(
            "Found series '{BazarrTitle}' (SonarrSeriesId={SonarrSeriesId}) matching '{RequestedTitle}'",
            show.Title,
            show.SonarrSeriesId,
            seriesTitle);

        return await FindEpisodeIdAsync(show, season, episode, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int?> FindEpisodeIdAsync(BazarrSeries show, int season, int episode, CancellationToken cancellationToken)
    {
        var episodes = await GetEpisodesAsync(show.SonarrSeriesId, cancellationToken).ConfigureAwait(false);
        var ep = episodes.FirstOrDefault(e => e.Season == season && e.Episode == episode);

        if (ep != null)
        {
            _logger.LogDebug("Found Sonarr Episode ID {EpisodeId} for S{Season}E{Episode}", ep.SonarrEpisodeId, season, episode);
        }
        else
        {
            _logger.LogWarning("No episode found in Bazarr for {Title} S{Season}E{Episode}", show.Title, season, episode);
        }

        return ep?.SonarrEpisodeId;
    }

    private static bool ContainsEither(string first, string second)
        => first.Contains(second, StringComparison.OrdinalIgnoreCase) || second.Contains(first, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public async Task<int> GetSeriesIdByEpisodeIdAsync(int sonarrEpisodeId, CancellationToken cancellationToken = default)
    {
        // Ask Bazarr for this one episode instead of walking every series' episode list
        // (that took ~1 request per series - minutes on large libraries, so clients timed out).
        var episodes = await GetDataAsync<BazarrEpisode>($"/api/episodes?episodeid[]={sonarrEpisodeId}", cancellationToken).ConfigureAwait(false);

        return episodes.FirstOrDefault(e => e.SonarrEpisodeId == sonarrEpisodeId)?.SonarrSeriesId
            ?? throw new InvalidOperationException($"Could not find series for episode ID {sonarrEpisodeId}");
    }

    /// <inheritdoc />
    public Task<SubtitleSearchResult> SearchMovieSubtitlesAsync(int radarrId, string language, int timeoutSeconds = 0, CancellationToken cancellationToken = default)
        => SearchAsync($"/api/providers/movies?radarrid={radarrId}", $"movie {radarrId}", language, timeoutSeconds, cancellationToken);

    /// <inheritdoc />
    public Task<SubtitleSearchResult> SearchEpisodeSubtitlesAsync(int sonarrEpisodeId, string language, int timeoutSeconds = 0, CancellationToken cancellationToken = default)
        => SearchAsync($"/api/providers/episodes?episodeid={sonarrEpisodeId}", $"episode {sonarrEpisodeId}", language, timeoutSeconds, cancellationToken);

    /// <summary>
    /// Starts a Bazarr search, joins an identical in-flight one, or hands over the results of one that
    /// outran its caller's timeout. Callers that hit <paramref name="timeoutSeconds"/> get an in-progress
    /// result while the search keeps running - joining a search must never block longer than starting one.
    /// </summary>
    private async Task<SubtitleSearchResult> SearchAsync(string path, string item, string language, int timeoutSeconds, CancellationToken cancellationToken)
    {
        var cacheKey = CacheKeyPrefix + path;

        // A search that outran its caller's timeout leaves its results for the next search, once
        if (_cache.TryGetValue(cacheKey, out IReadOnlyList<SubtitleOption>? cached) && cached != null)
        {
            _cache.Remove(cacheKey);
            _logger.LogInformation("Returning background search results for {Item} ({Count} subtitles)", item, cached.Count);
            return InLanguage(cached, fromCache: true);
        }

        // Lazy guarantees the Bazarr search starts exactly once even when callers race here.
        var searchTask = _inFlightSearches.GetOrAdd(
            path,
            _ => new Lazy<Task<IReadOnlyList<SubtitleOption>>>(() => RunSearchAsync(path, item, language))).Value;

        if (timeoutSeconds > 0)
        {
            var timeoutTask = Task.Delay(TimeSpan.FromSeconds(timeoutSeconds), cancellationToken);
            if (await Task.WhenAny(searchTask, timeoutTask).ConfigureAwait(false) != searchTask)
            {
                _logger.LogInformation(
                    "Search timeout ({Timeout}s) reached for {Item}. Search continues in background.",
                    timeoutSeconds,
                    item);

                return new SubtitleSearchResult { Subtitles = [], SearchInProgress = true };
            }
        }

        var subtitles = await searchTask.ConfigureAwait(false);

        // Answered in time, so nothing is kept: the next search asks Bazarr again
        _cache.Remove(cacheKey);
        return InLanguage(subtitles, fromCache: false);

        // Bazarr answers with every language it found, and searches in other languages share that answer
        SubtitleSearchResult InLanguage(IReadOnlyList<SubtitleOption> found, bool fromCache)
        {
            var matching = SubtitleLanguageHelper.FilterByLanguage(found, language).ToList();
            _logger.LogInformation(
                "Subtitle search for {Item}: {Total} total subtitles [{Languages}], {Filtered} after filtering for language '{Language}'{CacheInfo}",
                item,
                found.Count,
                string.Join(", ", found.Select(s => s.Language).Distinct()),
                matching.Count,
                language,
                fromCache ? " (from cache)" : string.Empty);

            return new SubtitleSearchResult { Subtitles = matching, FromCache = fromCache };
        }
    }

    /// <summary>
    /// Owns a single in-flight search: keeps the result for a caller that timed out and always releases
    /// the in-flight slot, whether the caller is still waiting or has already timed out.
    /// </summary>
    private async Task<IReadOnlyList<SubtitleOption>> RunSearchAsync(string path, string item, string language)
    {
        try
        {
            _logger.LogInformation("Searching subtitles for {Item} in language {Language}. This may take a while...", item, language);

            // CancellationToken.None so the search survives the Jellyfin request being cancelled
            var result = await GetDataAsync<SubtitleOption>(path, CancellationToken.None).ConfigureAwait(false);
            _cache.Set(CacheKeyPrefix + path, result, SearchResultCacheDuration);
            _logger.LogInformation("Search completed for {Item}. Found {Count} subtitles.", item, result.Count);

            return result;
        }
        catch (Exception ex)
        {
            // Failures are deliberately not cached so the next search retries.
            _logger.LogError(ex, "Search failed for {Item}", item);
            throw;
        }
        finally
        {
            _inFlightSearches.TryRemove(path, out _);
        }
    }

    /// <inheritdoc />
    public Task<bool> DownloadMovieSubtitleAsync(DownloadRequest request, CancellationToken cancellationToken = default)
        => DownloadAsync(
            "/api/providers/movies",
            $"movie {request.RadarrId}",
            request.Provider,
            new
            {
                radarrid = request.RadarrId,
                provider = request.Provider,
                subtitle = request.Subtitle,
                hi = request.Hi,
                forced = request.Forced,
                original_format = request.OriginalFormat
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<bool> DownloadEpisodeSubtitleAsync(DownloadRequest request, CancellationToken cancellationToken = default)
        => DownloadAsync(
            "/api/providers/episodes",
            $"episode {request.SonarrEpisodeId}",
            request.Provider,
            new
            {
                seriesid = request.SonarrSeriesId,
                episodeid = request.SonarrEpisodeId,
                provider = request.Provider,
                subtitle = request.Subtitle,
                hi = request.Hi,
                forced = request.Forced,
                original_format = request.OriginalFormat
            },
            cancellationToken);

    private async Task<bool> DownloadAsync<T>(string path, string item, string provider, T body, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Downloading subtitle for {Item} from {Provider}", item, provider);

        using var request = CreateRequest(HttpMethod.Post, path);
        request.Content = JsonContent.Create(body);
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (response.IsSuccessStatusCode)
        {
            _logger.LogInformation("Successfully downloaded subtitle for {Item}", item);
            return true;
        }

        var content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogWarning("Failed to download subtitle for {Item}: {StatusCode} - {Content}", item, response.StatusCode, content);
        return false;
    }

    /// <inheritdoc />
    public Task<int> GetMovieHistoryCountAsync(int radarrId, CancellationToken cancellationToken = default)
        => GetHistoryCountAsync($"/api/movies/history?radarrid={radarrId}&length=1", cancellationToken);

    /// <inheritdoc />
    public Task<int> GetEpisodeHistoryCountAsync(int sonarrEpisodeId, CancellationToken cancellationToken = default)
        => GetHistoryCountAsync($"/api/episodes/history?episodeid={sonarrEpisodeId}&length=1", cancellationToken);

    private async Task<int> GetHistoryCountAsync(string path, CancellationToken cancellationToken)
        => (await GetAsync<BazarrResponse<object>>(path, cancellationToken).ConfigureAwait(false))?.Total ?? 0;

    /// <inheritdoc />
    public async Task<IReadOnlyList<BazarrLanguage>> GetLanguagesAsync()
        // Unlike the other endpoints, this one answers with a bare array
        => await GetAsync<List<BazarrLanguage>>("/api/system/languages", CancellationToken.None).ConfigureAwait(false) ?? [];

    /// <inheritdoc />
    public async Task<ConnectionTestResult> TestConnectionAsync()
    {
        try
        {
            var languages = await GetLanguagesAsync().ConfigureAwait(false);
            return new ConnectionTestResult
            {
                Success = true,
                Message = $"Connected successfully. {languages.Count} languages available."
            };
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(
                ex,
                "Failed to connect to Bazarr at {Url}: {Message}",
                _configProvider.BazarrUrl,
                ex.Message);
            return new ConnectionTestResult
            {
                Success = false,
                Message = $"Connection failed: {ex.Message}"
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Unexpected error testing Bazarr connection at {Url}: {Type} - {Message}",
                _configProvider.BazarrUrl,
                ex.GetType().Name,
                ex.Message);
            return new ConnectionTestResult
            {
                Success = false,
                Message = $"Unexpected error: {ex.Message}"
            };
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string endpoint)
    {
        var request = new HttpRequestMessage(method, _configProvider.BazarrUrl.TrimEnd('/') + endpoint);
        request.Headers.Add("X-API-KEY", _configProvider.BazarrApiKey);
        return request;
    }

    /// <summary>
    /// Normalizes a title for fuzzy matching by replacing common leetspeak substitutions.
    /// </summary>
    /// <param name="title">The title to normalize.</param>
    /// <returns>Normalized title with leetspeak characters replaced.</returns>
    private static string NormalizeTitle(string title)
    {
        if (string.IsNullOrEmpty(title))
        {
            return title;
        }

        // Replace common leetspeak substitutions
        return title
            .Replace("1", "I", StringComparison.OrdinalIgnoreCase)
            .Replace("0", "O", StringComparison.OrdinalIgnoreCase)
            .Replace("3", "E", StringComparison.OrdinalIgnoreCase)
            .Replace("4", "A", StringComparison.OrdinalIgnoreCase)
            .Replace("5", "S", StringComparison.OrdinalIgnoreCase)
            .Replace("7", "T", StringComparison.OrdinalIgnoreCase)
            .Replace("8", "B", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Validates HTTP response and ensures it contains JSON, not HTML or redirects.
    /// </summary>
    /// <param name="response">The HTTP response to validate.</param>
    /// <param name="endpoint">The endpoint that was called (for logging).</param>
    /// <exception cref="InvalidOperationException">Thrown when response is invalid (HTML, redirect, etc).</exception>
    /// <exception cref="HttpRequestException">Thrown when Bazarr returns an error status, carrying its own message.</exception>
    private async Task ValidateResponseAsync(HttpResponseMessage response, string endpoint)
    {
        // Check for redirect responses (301, 302, etc.)
        if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400)
        {
            _logger.LogError(
                "Bazarr returned redirect status {StatusCode} for {Endpoint}",
                response.StatusCode,
                endpoint);
            throw new InvalidOperationException(
                $"Bazarr returned a redirect ({response.StatusCode}). This typically indicates the URL is incorrect " +
                "or there's an intermediary (like a reverse proxy or authentication layer) intercepting the request. " +
                "The plugin needs direct access to Bazarr's API. Check your Bazarr URL configuration.");
        }

        // Check if response is actually HTML (indicates wrong endpoint or intercepted request)
        var contentType = response.Content.Headers.ContentType?.MediaType;
        if (contentType?.Contains("html", StringComparison.OrdinalIgnoreCase) == true)
        {
            var preview = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var shortPreview = preview.Length > 300 ? string.Concat(preview.AsSpan(0, 300), "...") : preview;

            _logger.LogError(
                "Bazarr returned HTML instead of JSON for {Endpoint}. Content-Type: {ContentType}. " +
                "Response preview: {Preview}",
                endpoint,
                contentType,
                shortPreview);

            throw new InvalidOperationException(
                "Bazarr returned HTML instead of JSON. Possible causes:\n" +
                "- Incorrect Bazarr URL (use base URL like http://localhost:6767, not http://localhost:6767/api)\n" +
                "- Proxy or authentication layer intercepting the request (if using auth proxy, bypass it for /api/* or use internal URL)\n" +
                "- API endpoint doesn't exist or Bazarr version incompatibility\n\n" +
                $"Response preview: {(preview.Length > 100 ? string.Concat(preview.AsSpan(0, 100), "...") : preview)}");
        }

        // Check for non-JSON content types
        if (contentType != null &&
            !contentType.Contains("json", StringComparison.OrdinalIgnoreCase) &&
            !contentType.Contains("text", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "Unexpected content type {ContentType} for {Endpoint}",
                contentType,
                endpoint);
        }

        // Now check for HTTP errors. Bazarr explains the failure in a JSON-encoded string body
        // (e.g. "All providers are throttled"), so surface that instead of a bare status code.
        if (!response.IsSuccessStatusCode)
        {
            var body = (await response.Content.ReadAsStringAsync().ConfigureAwait(false)).Trim().Trim('"');
            var detail = body.Length switch
            {
                0 => response.ReasonPhrase,
                > 200 => body[..200],
                _ => body
            };

            _logger.LogError("Bazarr returned {StatusCode} for {Endpoint}: {Detail}", (int)response.StatusCode, endpoint, detail);

            throw new HttpRequestException(
                $"Bazarr returned {(int)response.StatusCode} for {endpoint}: {detail}",
                null,
                response.StatusCode);
        }
    }
}
