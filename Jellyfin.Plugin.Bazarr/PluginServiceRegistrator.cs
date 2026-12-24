using System;
using Jellyfin.Plugin.Bazarr.Providers;
using Jellyfin.Plugin.Bazarr.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Subtitles;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Bazarr;

/// <summary>
/// Registers plugin services with the DI container.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddMemoryCache();
        serviceCollection.AddSingleton<IBazarrConfigProvider, PluginConfigProvider>();
        serviceCollection.AddHttpClient<IBazarrService, BazarrService>(client =>
        {
            // The search timeout setting only answers the dialog early: the search goes on in the background
            client.Timeout = TimeSpan.FromMinutes(20);
        });

        // Register subtitle handlers
        serviceCollection.AddSingleton<MovieSubtitleHandler>();
        serviceCollection.AddSingleton<EpisodeSubtitleHandler>();

        // Register the subtitle provider so it appears in Jellyfin's subtitle search
        serviceCollection.AddSingleton<ISubtitleProvider, BazarrSubtitleProvider>();
    }
}
