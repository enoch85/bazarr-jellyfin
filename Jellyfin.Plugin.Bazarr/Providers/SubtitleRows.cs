using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Bazarr.Api.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Bazarr.Providers;

/// <summary>
/// Builds the rows of Jellyfin's subtitle list from Bazarr's results.
/// </summary>
public static class SubtitleRows
{
    /// <summary>
    /// Creates one row per subtitle in the requested language, or the in-progress row.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="itemType">The type of the item, "movie" or "episode".</param>
    /// <param name="bazarrId">The Radarr ID of the movie or the Sonarr ID of the episode.</param>
    /// <param name="item">The item in the library, if found.</param>
    /// <param name="result">Bazarr's results.</param>
    /// <param name="language">The requested language code.</param>
    /// <returns>The rows to show.</returns>
    public static IEnumerable<RemoteSubtitleInfo> Create(ILogger logger, string itemType, int bazarrId, BaseItem? item, SubtitleSearchResult result, string language)
    {
        if (result.SearchInProgress)
        {
            return SubtitlePlaceholder.SearchInProgress();
        }

        var matching = SubtitleLanguageHelper.FilterByLanguage(result.Subtitles, language).ToList();
        logger.LogInformation(
            "Subtitle search for {ItemType} {BazarrId}: {Total} total subtitles [{Languages}], {Filtered} after filtering for language '{Language}'{CacheInfo}",
            itemType,
            bazarrId,
            result.Subtitles.Count,
            string.Join(", ", result.Subtitles.Select(s => s.Language).Distinct()),
            matching.Count,
            language,
            result.FromCache ? " (from cache)" : string.Empty);

        return matching.Select(s => new RemoteSubtitleInfo
        {
            // All that GetSubtitles needs for the download, separated by | because subtitle data may contain a :
            Id = $"{itemType}|{bazarrId}|{s.Provider}|{s.HearingImpaired ?? "False"}|{s.Forced ?? "False"}|{Uri.EscapeDataString(s.Subtitle)}|{item?.Id ?? Guid.Empty:N}",
            Name = s.Release,
            ProviderName = "Bazarr",
            Format = SubtitleLanguageHelper.GetSubtitleFormat(s.OriginalFormat),
            ThreeLetterISOLanguageName = s.Language,
            Comment = SubtitleLanguageHelper.FormatSubtitleComment(s),
            IsHashMatch = s.Matches?.Contains("hash") ?? false,
            HearingImpaired = s.HearingImpaired == "True",
            Forced = s.Forced == "True"
        });
    }
}
