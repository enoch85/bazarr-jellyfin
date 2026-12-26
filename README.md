# Jellyfin Bazarr Plugin

[![GitHub Release](https://img.shields.io/github/v/release/enoch85/bazarr-jellyfin)](https://github.com/enoch85/bazarr-jellyfin/releases)
[![License](https://img.shields.io/github/license/enoch85/bazarr-jellyfin)](LICENSE)

## Overview

This plugin integrates Jellyfin with [Bazarr](https://www.bazarr.media/) to provide on-demand subtitle searching and downloading. Instead of navigating to Bazarr's web UI, users can search and download subtitles directly from Jellyfin's native subtitle interface.

## Features

- Native Integration - Uses Jellyfin's built-in subtitle search UI
- Movies & Episodes - Full support for both content types
- Background Search - Long searches continue in background, UI stays responsive
- One-Click Download - Select and download subtitles instantly
- Auto-Refresh - Library automatically refreshes after download

## How it works

**1. Edit subtitle**

<img width="250" height="360" alt="image" src="https://github.com/user-attachments/assets/1ee42d05-0da1-4ee8-9bc1-4e3e8fcce3ea" />

**2. Choose language, and hit search**

<img width="550" height="150" alt="image" src="https://github.com/user-attachments/assets/b14ddf3c-f289-4bd3-b9fb-82c3ed9c7ee6" />

**3. If the search takes longer than your set value (default 25 seconds), this placeholder pops up.**

<img width="550" height="120" alt="image" src="https://github.com/user-attachments/assets/aaa977ca-05c6-4d23-a72a-bac45a60885a" />


## Architecture

### Data Flow

```mermaid
flowchart TB
    subgraph media[Shared Media Folders]
        folders["/movies    /tv"]
    end
    
    subgraph arr[*arr Stack]
        sonarr["Sonarr (:8989)"]
        radarr["Radarr (:7878)"]
        bazarr["Bazarr (:6767)"]
        sonarr --> bazarr
        radarr --> bazarr
    end
    
    subgraph jf[Jellyfin]
        plugin[Bazarr Plugin]
    end
    
    bazarr -->|writes subtitles| media
    media -->|reads| jf
    plugin <-->|API| bazarr
```

### Search & Download Flow

<div style="display: grid; grid-template-columns: 1fr 1fr; gap: 20px;">

**Search Flow**

```mermaid
flowchart TB
    A[User clicks Search] --> B[Plugin receives IMDB/TVDB ID]
    B --> C[Lookup Bazarr ID]
    C --> D[Search subtitles]
    D --> E{Results within 25s?}
    E -->|Yes| F[Return subtitle list]
    E -->|No| G[Return placeholder]
    G --> H[Search continues in background]
    H --> I[Results kept for the next search]
    I --> J[Click Search again]
    J --> F
```

**Download Flow**

```mermaid
flowchart TB
    A[Select subtitle] --> B[Plugin decodes ID]
    B --> C[POST to Bazarr]
    C --> D[Bazarr downloads .srt]
    D --> E[Trigger library refresh]
    E --> F[Subtitle in player]
```

</div>

## Installation

**From Repository (Recommended)**

1. Go to **Dashboard → Plugins** and click **Manage Repositories**
2. Click **New Repository**, give it a name, enter `https://raw.githubusercontent.com/enoch85/bazarr-jellyfin/main/manifest.json` and click **Add**
3. Go back to **Plugins**, click **Available** and open **Bazarr**
4. Click **Install** and restart Jellyfin

**Manual Installation**

1. Download latest release from [GitHub Releases](https://github.com/enoch85/bazarr-jellyfin/releases)
2. Extract to plugins directory:
   - Linux: `~/.local/share/jellyfin/plugins/Bazarr/`
   - Docker: `/config/plugins/Bazarr/`
   - Windows: `%AppData%\Jellyfin\plugins\Bazarr\`
3. Restart Jellyfin

## Configuration

Navigate to **Dashboard → Plugins → Bazarr → Settings**:

| Setting | Description |
|---------|-------------|
| **Bazarr URL** | Your Bazarr instance URL (e.g., `http://localhost:6767`) |
| **Bazarr API Key** | API key from Bazarr Settings → General |
| **Enable for Movies** | Allow subtitle search for movies |
| **Enable for Episodes** | Allow subtitle search for TV episodes |
| **Search Timeout** | UI timeout before showing placeholder (default: 25s). Search continues in background. |

Click **Test Connection** to verify your settings.

## Development

### Prerequisites

- .NET 10.0 SDK
- Jellyfin Server 12.0+ for testing

### Building

```bash
git clone https://github.com/enoch85/bazarr-jellyfin.git
cd bazarr-jellyfin
dotnet build
```

### Testing

```bash
dotnet test                 # unit tests
dev-env/e2e/run-e2e.sh      # Playwright tests against a real Jellyfin server
```

See [dev-env/e2e/README.md](dev-env/e2e/README.md) for what the end-to-end suite provisions.

### Release Process

```bash
git tag -a v1.x.x -m "Description" && git push origin v1.x.x
```

The GitHub Actions workflow automatically builds and publishes the release.

## Reverse Proxy Setup

If Bazarr is behind an authentication proxy (Authentik, Authelia, Keycloak, etc.), the plugin **cannot authenticate** with OAuth2 - it only has an API key for Bazarr.

**Solution**: Bypass authentication for Bazarr's API paths.

### Traefik + Authentik

```yaml
http:
  routers:
    bazarr-api:
      rule: "Host(`bazarr.example.com`) && PathPrefix(`/api`)"
      service: bazarr
      # No authentik middleware - direct access
    bazarr-ui:
      rule: "Host(`bazarr.example.com`)"
      service: bazarr
      middlewares:
        - authentik
      priority: 1
```

### Nginx

```nginx
location /api/ {
    proxy_pass http://bazarr:6767/api/;
    # No auth for API
}

location / {
    proxy_pass http://bazarr:6767/;
    auth_request /auth;
}
```

### Docker Internal Network (Recommended)

Use the internal container name instead of the external URL:

```
Plugin config: http://bazarr:6767
Browser access: https://bazarr.example.com (with auth)
```

### Security Note

Don't worry - this is safe:

- **Internal URLs** (`localhost`, `http://bazarr:6767`) never leave your machine/Docker network
- **Bazarr's API key** still protects all API endpoints, even without the auth proxy
- You're only bypassing the *external* authentication layer, not removing security

## Troubleshooting

### Subtitle search shows "Search in progress"

This is normal when Bazarr takes longer than the search timeout. The search continues in the background; search again in a moment to see the results.

### Subtitle search shows "Search failed"

The row's comment carries Bazarr's own message. The most common one is `All providers are throttled`: a provider hit its rate or download limit - often right after a download - so Bazarr benched it for 1-3 hours. Check **Bazarr → System → Providers** for the retry time, or enable more providers.

### Downloaded subtitle doesn't appear

The plugin triggers a library refresh after download. If it still doesn't appear:
1. Manually refresh the item in Jellyfin
2. Check that Bazarr successfully downloaded the file to the media folder

### Movie/Episode not found in Bazarr

Ensure the item exists in Radarr/Sonarr and Bazarr has synced. The plugin matches movies by IMDB ID, and episodes by series TVDB/IMDB ID or title.

### Connection test fails with HTML/redirect errors

See [Reverse Proxy Setup](#reverse-proxy-setup) if using an authentication proxy.

Otherwise, verify your URL format:
- Use base URL: `http://localhost:6767` (not `http://localhost:6767/api`)
- Check network access from Jellyfin to Bazarr
- Test: `http://your-bazarr-url/api/system/languages` should return JSON, not HTML

## License

[GPLv3](LICENSE)

## Contributing

Contributions welcome! Please open an issue or PR on [GitHub](https://github.com/enoch85/bazarr-jellyfin).
