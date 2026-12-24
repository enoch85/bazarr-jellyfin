using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Bazarr.Api.Models;

/// <summary>
/// Represents a generic Bazarr API response.
/// </summary>
/// <typeparam name="T">The type of data in the response.</typeparam>
public class BazarrResponse<T>
{
    /// <summary>
    /// Gets or sets the data array.
    /// </summary>
    [JsonPropertyName("data")]
    public IReadOnlyList<T>? Data { get; set; }

    /// <summary>
    /// Gets or sets the total number of records.
    /// </summary>
    [JsonPropertyName("total")]
    public int Total { get; set; }
}
