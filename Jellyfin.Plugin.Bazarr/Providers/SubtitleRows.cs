using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Bazarr.Api.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.Bazarr.Providers;

/// <summary>
/// Builds the rows of Jellyfin's subtitle list from Bazarr's results.
/// </summary>
public static class SubtitleRows
{
    /// <summary>
    /// Creates one row per subtitle, or the in-progress row.
    /// </summary>
    /// <param name="itemType">The type of the item, "movie" or "episode".</param>
    /// <param name="bazarrId">The Radarr ID of the movie or the Sonarr ID of the episode.</param>
    /// <param name="item">The item in the library, if found.</param>
    /// <param name="result">Bazarr's results.</param>
    /// <returns>The rows to show.</returns>
    public static IEnumerable<RemoteSubtitleInfo> Create(string itemType, int bazarrId, BaseItem? item, SubtitleSearchResult result)
    {
        if (result.SearchInProgress)
        {
            return SubtitlePlaceholder.SearchInProgress();
        }

        return result.Subtitles.Select(s => new RemoteSubtitleInfo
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
