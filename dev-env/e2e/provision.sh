#!/usr/bin/env bash
# Provisions a real Jellyfin server with the Bazarr plugin installed, ready for the
# Playwright end-to-end tests. Idempotent: re-running resets Jellyfin's data directory.
set -euo pipefail

JF_ROOT="${JF_ROOT:-/opt/jf}"
JF_URL="${JF_URL:-http://127.0.0.1:8096}"
JF_VERSION="${JF_VERSION:-12.4}"
JF_USER=dev
JF_PASS=dev123
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

log() { echo "[provision] $*"; }
api() { curl -sS --max-time 60 -H "Authorization: MediaBrowser Token=\"$TOKEN\"" "$@"; }

# --- 0. Dependencies ---------------------------------------------------------------
# ffmpeg builds the test media and is what Jellyfin transcodes with; the rest are the
# shared libraries Playwright's Chromium needs in order to launch. A missing Chromium
# library is the nastier of the two failures - it surfaces as an opaque browser launch
# error midway through the test run, long after provisioning reported success. Set
# SKIP_DEPS=1 to manage these yourself.
#
# Each entry is package=a soname it provides, or "-" to look for a binary instead.
DEPS=(ffmpeg=- libnss3=libnss3.so libnspr4=libnspr4.so libatk1.0-0=libatk-1.0.so
      libatk-bridge2.0-0=libatk-bridge-2.0.so libatspi2.0-0=libatspi.so
      libcups2=libcups.so libxcomposite1=libXcomposite.so libxdamage1=libXdamage.so
      libxkbcommon0=libxkbcommon.so libpango-1.0-0=libpango-1.0.so libcairo2=libcairo.so)

missing=()
for dep in "${DEPS[@]}"; do
    pkg="${dep%%=*}" soname="${dep#*=}"
    if [ "$soname" = "-" ]; then
        command -v "$pkg" >/dev/null || missing+=("$pkg")
    elif ! PATH="/sbin:/usr/sbin:$PATH" ldconfig -p 2>/dev/null | grep -qF "$soname"; then
        missing+=("$pkg")
    fi
done

if [ "${#missing[@]}" -gt 0 ] && [ "${SKIP_DEPS:-0}" = "1" ]; then
    log "SKIP_DEPS=1, not installing - but these look missing: ${missing[*]}"
elif [ "${#missing[@]}" -gt 0 ]; then
    log "installing missing dependencies: ${missing[*]}"
    command -v apt-get >/dev/null \
        || { log "no apt-get here, install these yourself: ${missing[*]}"; exit 1; }
    SUDO=""
    if [ "$(id -u)" != 0 ]; then
        command -v sudo >/dev/null \
            || { log "need root to install: ${missing[*]}"; exit 1; }
        SUDO=sudo
    fi
    apt_get() { $SUDO apt-get -y -qq "$@"; }

    # A sandboxed container cannot drop privileges to the _apt user ("Failed to
    # setgroups") and cannot write /var/cache/apt/archives/partial, which _apt owns and
    # which we may hold no CAP_CHOWN to fix. The plain install runs first so a normal
    # machine keeps apt's own hardening; only the retry turns that sandbox off and
    # redirects the download cache somewhere writable.
    apt_get update || true
    if ! apt_get install --no-install-recommends "${missing[@]}"; then
        log "apt failed, retrying without apt's privilege-drop sandbox"
        APT_CACHE="${TMPDIR:-/tmp}/jf-e2e-apt"
        mkdir -p "$APT_CACHE/partial"
        APT_OPTS=(-o APT::Sandbox::User=root -o Acquire::ForceIPv4=true
                  -o Dir::Cache::archives="$APT_CACHE")
        apt_get update "${APT_OPTS[@]}" || true
        apt_get install --no-install-recommends "${missing[@]}" "${APT_OPTS[@]}"
    fi
    # A first pass that fetched everything but tripped over postinst ordering leaves
    # packages unpacked-but-unconfigured (dpkg state "iU"); this finishes them.
    $SUDO dpkg --configure -a
fi

command -v ffmpeg >/dev/null || { log "ffmpeg is required (apt-get install ffmpeg)"; exit 1; }

# --- 1. Jellyfin server + web UI -------------------------------------------------
if [ ! -x "$JF_ROOT/jellyfin/jellyfin" ] || [ "$(cat "$JF_ROOT/jf-version" 2>/dev/null)" != "$JF_VERSION" ]; then
    log "downloading Jellyfin $JF_VERSION"
    rm -rf "$JF_ROOT/jellyfin"
    mkdir -p "$JF_ROOT"
    curl -sSL -o "$JF_ROOT/jellyfin.tar.gz" \
        "https://repo.jellyfin.org/files/server/linux/stable/v${JF_VERSION}/amd64/jellyfin_${JF_VERSION}-amd64.tar.gz"
    tar xzf "$JF_ROOT/jellyfin.tar.gz" -C "$JF_ROOT"
    rm -f "$JF_ROOT/jellyfin.tar.gz"
    echo "$JF_VERSION" > "$JF_ROOT/jf-version"
fi

# --- 2. Media ---------------------------------------------------------------------
# The IMDB ID in the folder name is what Bazarr matches on - Bazarr's /api/movies
# response exposes imdbId and nothing else. One movie per scenario.
make_movie() {
    local dir="$JF_ROOT/media/movies/$1" file="$2"
    [ -f "$dir/$file" ] && return 0
    mkdir -p "$dir"
    cp "$JF_ROOT/media/sample.mkv" "$dir/$file"
}
log "creating test media"
mkdir -p "$JF_ROOT/media"
[ -f "$JF_ROOT/media/sample.mkv" ] || ffmpeg -y -loglevel error -f lavfi \
    -i testsrc=size=320x180:rate=5:duration=2 -c:v libx264 -preset ultrafast "$JF_ROOT/media/sample.mkv"
make_movie "Alpha Movie (2001) [imdbid-tt90000001]" "Alpha.Movie.2001.1080p.BluRay.x264.mkv"
make_movie "Bravo Movie (2002) [imdbid-tt90000002]" "Bravo.Movie.2002.1080p.BluRay.x264.mkv"
make_movie "Charlie Movie (2003) [imdbid-tt90000003]" "Charlie.Movie.2003.1080p.BluRay.x264.mkv"

# One episode per scenario, for the same reason as the movies. Each series exercises one
# step of the plugin's episode lookup chain against FakeBazarr's series list. $3 is an
# optional episode NFO, $4 an optional tvshow.nfo - Jellyfin reads provider IDs and titles
# from them because the metadata fetchers are off.
make_episode() {
    local show="$JF_ROOT/media/shows/$1" file="$2"
    [ -f "$show/Season ${5:-01}/$file" ] && return 0
    mkdir -p "$show/Season ${5:-01}"
    cp "$JF_ROOT/media/sample.mkv" "$show/Season ${5:-01}/$file"
    [ -z "${3:-}" ] || printf '%s\n' "$3" > "$show/Season ${5:-01}/${file%.mkv}.nfo"
    [ -z "${4:-}" ] || printf '%s\n' "$4" > "$show/tvshow.nfo"
}
episode_nfo() { echo "<episodedetails><title>Pilot</title><season>1</season><episode>1</episode>$1</episodedetails>"; }
make_episode "Alpha Show [tvdbid-1001]" "Alpha Show S01E01.mkv"
make_episode "Bravo Show [tvdbid-1999] [imdbid-tt2000002]" "Bravo Show S01E01.mkv"
make_episode "Charlie Show" "Charlie Show S01E01.mkv" "$(episode_nfo '<uniqueid type="tvdb">3003</uniqueid>')"
make_episode "Delta Show" "Delta Show S01E01.mkv" "$(episode_nfo '<uniqueid type="imdb">tt4000004</uniqueid>')"
make_episode "Echo Show" "Echo Show S01E01.mkv" "" \
    '<tvshow><title>Echo Lokal</title><originaltitle>Echo Original</originaltitle></tvshow>'
make_episode "Foxtrot Show" "Foxtrot Show S01E01.mkv"
make_episode "Golf Show" "Golf Show S01E01.mkv"
make_episode "Hotel Show [tvdbid-8008]" "Hotel Show S02E05.mkv" "" "" 02
make_episode "Juliet Show" "Juliet Show S01E01.mkv"

# --- 3. Plugin --------------------------------------------------------------------
log "building plugin"
# publish only copies files newer than the target, so a build from another checkout could stay
rm -rf "$JF_ROOT/plugin-build"
dotnet publish "$REPO_ROOT/Jellyfin.Plugin.Bazarr/Jellyfin.Plugin.Bazarr.csproj" \
    -c Release -o "$JF_ROOT/plugin-build" --nologo -v q

stop_jellyfin() {
    local pids=()
    for p in /proc/[0-9]*; do
        case "$( { tr '\0' ' ' < "$p/cmdline"; } 2>/dev/null )" in
            *"jellyfin --datadir $JF_ROOT/data"*) pids+=("${p#/proc/}") ;;
        esac
    done
    [ "${#pids[@]}" -gt 0 ] || return 0
    kill "${pids[@]}" 2>/dev/null || true
    # Wait for the process, not its port: it keeps writing the log while it shuts down
    for _ in $(seq 1 30); do
        kill -0 "${pids[@]}" 2>/dev/null || return 0
        sleep 1
    done
}
stop_jellyfin
rm -rf "$JF_ROOT/data" "$JF_ROOT/cache"
mkdir -p "$JF_ROOT/data/plugins/Bazarr_1.0.0.0"
cp "$JF_ROOT/plugin-build/Jellyfin.Plugin.Bazarr.dll" "$JF_ROOT/data/plugins/Bazarr_1.0.0.0/"

# --- 4. Start ---------------------------------------------------------------------
log "starting Jellyfin"
# The dead proxy keeps Jellyfin offline. While a new library is not resolved yet, Jellyfin ignores
# its fetcher settings, looks the shows up online and renames them.
(cd "$JF_ROOT/jellyfin" && https_proxy=http://127.0.0.1:9 nohup ./jellyfin \
    --datadir "$JF_ROOT/data" --cachedir "$JF_ROOT/cache" \
    --webdir "$JF_ROOT/jellyfin/jellyfin-web" --ffmpeg "$(command -v ffmpeg)" \
    > "$JF_ROOT/jellyfin.log" 2>&1 &)

# /System/Info/Public answers from the setup app while the server is still booting;
# /Startup/User only returns 200 once the real host is up.
for _ in $(seq 1 120); do
    [ "$(curl -s -o /dev/null -w '%{http_code}' --max-time 5 "$JF_URL/Startup/User" || true)" = "200" ] && break
    sleep 1
done
grep -q "Loaded assembly Jellyfin.Plugin.Bazarr" "$JF_ROOT/jellyfin.log" || { log "plugin did not load"; exit 1; }

# --- 5. Startup wizard ------------------------------------------------------------
log "running startup wizard"
curl -sS --max-time 30 -o /dev/null "$JF_URL/Startup/User"   # creates the default user
curl -sS --max-time 30 -o /dev/null -X POST "$JF_URL/Startup/Configuration" -H 'Content-Type: application/json' \
    -d '{"UICulture":"en-US","MetadataCountryCode":"US","PreferredMetadataLanguage":"en"}'
curl -sS --max-time 30 -o /dev/null -X POST "$JF_URL/Startup/User" -H 'Content-Type: application/json' \
    -d "{\"Name\":\"$JF_USER\",\"Password\":\"$JF_PASS\"}"
curl -sS --max-time 30 -o /dev/null -X POST "$JF_URL/Startup/RemoteAccess" -H 'Content-Type: application/json' \
    -d '{"EnableRemoteAccess":true,"EnableAutomaticPortMapping":false}'
curl -sS --max-time 30 -o /dev/null -X POST "$JF_URL/Startup/Complete"

TOKEN=$(curl -sS --max-time 30 -X POST "$JF_URL/Users/AuthenticateByName" -H 'Content-Type: application/json' \
    -H 'Authorization: MediaBrowser Client="e2e", Device="cli", DeviceId="e2e-cli", Version="1.0"' \
    -d "{\"Username\":\"$JF_USER\",\"Pw\":\"$JF_PASS\"}" | grep -oE '"AccessToken":"[^"]+"' | cut -d'"' -f4)
[ -n "$TOKEN" ] || { log "authentication failed"; exit 1; }

# --- 6. Library -------------------------------------------------------------------
# Metadata fetchers are off: IDs come from the folder name.
log "adding movie library"
api -o /dev/null -X POST "$JF_URL/Library/VirtualFolders?name=Movies&collectionType=movies&refreshLibrary=true" \
    -H 'Content-Type: application/json' \
    -d "{\"LibraryOptions\":{\"PathInfos\":[{\"Path\":\"$JF_ROOT/media/movies\"}],\"EnableInternetProviders\":false,\"MetadataCountryCode\":\"US\",\"PreferredMetadataLanguage\":\"en\",\"TypeOptions\":[{\"Type\":\"Movie\",\"MetadataFetchers\":[],\"ImageFetchers\":[]}]}}"

log "adding show library"
api -o /dev/null -X POST "$JF_URL/Library/VirtualFolders?name=Shows&collectionType=tvshows&refreshLibrary=true" \
    -H 'Content-Type: application/json' \
    -d "{\"LibraryOptions\":{\"PathInfos\":[{\"Path\":\"$JF_ROOT/media/shows\"}],\"EnableInternetProviders\":false,\"MetadataCountryCode\":\"US\",\"PreferredMetadataLanguage\":\"en\",\"TypeOptions\":[{\"Type\":\"Series\",\"MetadataFetchers\":[],\"ImageFetchers\":[]},{\"Type\":\"Episode\",\"MetadataFetchers\":[],\"ImageFetchers\":[]}]}}"

api -o /dev/null -X POST "$JF_URL/Library/Refresh"
# Jellyfin 10.11 ignores AnyProviderIdEquals on /Items, so match on the item name -
# which is the folder name, IMDB tag included.
find_item() {
    local id=""
    for _ in $(seq 1 180); do
        id=$(api "$JF_URL/Items?IncludeItemTypes=Movie&Recursive=true" | IMDB="$1" perl -0ne '
            while (/"Name":"([^"]*)","ServerId":"[^"]*","Id":"([0-9a-f]{32})"/g) {
                print "$2\n" if index($1, $ENV{IMDB}) >= 0;
            }' | head -1)
        [ -n "$id" ] && { echo "$id"; return 0; }
        sleep 1
    done
    log "movie $1 was not scanned in with its IMDB id"
    return 1
}
ITEM_THROTTLED=$(find_item tt90000001)
ITEM_OK=$(find_item tt90000002)
ITEM_DOWNLOAD=$(find_item tt90000003)

# The episodes are looked up by the tests themselves; wait here until the scan has them all.
episodes_scanned() {
    api "$JF_URL/Items?IncludeItemTypes=Episode&Recursive=true" | grep -oE '"TotalRecordCount":[0-9]+' | cut -d: -f2
}
for _ in $(seq 1 180); do
    [ "$(episodes_scanned)" = "9" ] && break
    sleep 1
done
[ "$(episodes_scanned)" = "9" ] || { log "the 9 test episodes were not all scanned in"; exit 1; }

# --- 7. Plugin configuration ------------------------------------------------------
log "configuring Bazarr plugin -> ${BAZARR_URL:-http://127.0.0.1:16767}"
api -o /dev/null -X POST "$JF_URL/Plugins/72449d0e-7ba4-4ae7-a996-c00e6b06c8f8/Configuration" \
    -H 'Content-Type: application/json' \
    -d "{\"BazarrUrl\":\"${BAZARR_URL:-http://127.0.0.1:16767}\",\"BazarrApiKey\":\"devkey123456789012345\",\"EnableForMovies\":true,\"EnableForEpisodes\":true,\"SearchTimeoutSeconds\":25}"

cat > "$JF_ROOT/e2e.env" <<EOF
JF_URL=$JF_URL
JF_USER=$JF_USER
JF_PASS=$JF_PASS
JF_TOKEN=$TOKEN
JF_ITEM_THROTTLED=$ITEM_THROTTLED
JF_ITEM_OK=$ITEM_OK
JF_ITEM_DOWNLOAD=$ITEM_DOWNLOAD
JF_MEDIA=$JF_ROOT/media
JF_LOG=$JF_ROOT/jellyfin.log
EOF

log "ready - settings written to $JF_ROOT/e2e.env"
