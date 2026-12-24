# Cantus

[![CI](https://github.com/jav76/Cantus/actions/workflows/ci.yml/badge.svg)](https://github.com/jav76/Cantus/actions/workflows/ci.yml)
[![Docs](https://github.com/jav76/Cantus/actions/workflows/docs.yml/badge.svg)](https://cantus.docs.jav26122.net)
[![Release](https://img.shields.io/github/v/release/jav76/Cantus?color=blue)](https://github.com/jav76/Cantus/releases)
[![Docker](https://img.shields.io/badge/GHCR-cantus-blue?logo=docker)](https://github.com/jav76/Cantus/pkgs/container/cantus)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![Quality Gate Status](https://jav76.github.io/Cantus/badges/quality_gate.svg)](https://jav76.github.io/Cantus/)
[![Reliability Rating](https://jav76.github.io/Cantus/badges/reliability.svg)](https://jav76.github.io/Cantus/)
[![Security Rating](https://jav76.github.io/Cantus/badges/security.svg)](https://jav76.github.io/Cantus/)
[![Maintainability Rating](https://jav76.github.io/Cantus/badges/maintainability.svg)](https://jav76.github.io/Cantus/)
[![Coverage](https://jav76.github.io/Cantus/badges/coverage.svg)](https://jav76.github.io/Cantus/)
[![Lines of Code](https://jav76.github.io/Cantus/badges/ncloc.svg)](https://jav76.github.io/Cantus/)
[![Technical Debt](https://jav76.github.io/Cantus/badges/tech_debt.svg)](https://jav76.github.io/Cantus/)

Cantus is a self-hosted, real-time synchronized lyrics display platform. It follows your Spotify playback and shows synchronized lyrics across web browsers, desktop operating systems, and dedicated kiosk displays.

Full documentation is hosted at [cantus.docs.jav26122.net](https://cantus.docs.jav26122.net).

> [!IMPORTANT]
> **The next release removes Spotify sign-in and Spotify tracking.** It is planned for before **January 7, 2027**, when Spotify's updated [Developer Terms](https://developer.spotify.com/terms) and [Developer Policy](https://developer.spotify.com/policy) start to apply to existing apps. They restrict apps that combine Spotify playback with content from other services, such as lyrics.
>
> From then on, Cantus gets playback only from [media players on your computer](https://cantus.docs.jav26122.net/user-guide/local-players/), with no Spotify account:
>
> - **Linux desktop app**: follows any player that reports its track, including the Spotify app. This works today.
> - **Windows and macOS apps, and browsers**: show lyrics only for music playing on a Linux computer. Following players on Windows is planned, with no date yet. It is not planned for macOS.
> - **Phones and speakers**: music that plays only there gets no lyrics.
>
> What you can do now:
>
> - **Switch on Linux**: [turn on Local Sessions](https://cantus.docs.jav26122.net/operator-guide/self-hosting/#6-let-people-use-their-own-players) on your server, then choose **Use this computer's players**. Switching signs you out of Spotify and removes your paired Displays, so pair them again. Waiting is fine too: the new release is planned to keep them paired.
> - **Check your Docker tag**: `latest` moves to the new release at your next update. Pin a version, such as `0.8.0`, if you need more time.
>
> Until you update, Spotify sign-in is still there. If you register a Spotify app for Cantus, you accept Spotify's terms for that app and are responsible for following them. Cantus is not affiliated with or endorsed by Spotify.

![Cantus displaying real-time synchronized lyrics with dynamic album-art theming and an instrumental interlude countdown](docs/screenshots/Cantus_screenshot1.png)

---

## Features

- **Clock Synchronization**: Four-timestamp NTP-style clock offset estimation and smooth position interpolation filter network jitter.
- **Adaptive Polling**: Dynamically adjusts Spotify polling cadence (4.0s baseline playing, 2.5s/1.2s track-end acceleration, graduated backoff when paused/idle, and 20s background tab throttling) and halts polling when zero viewers are connected to conserve API quota.
- **Multi-Tier Lyrics Resolution**: SQLite cache first, then LRCLIB, then the optional NetEase fallback, with negative caching for tracks no provider has. See [Lyrics Providers](#lyrics-providers).
- **Find a Song by Lyrics**: Type a line you half remember. Cantus fuzzy-searches the lyrics it already has, falls back to NetEase and LRCLIB lyric search within rate limits, and lets you play or queue the best guess on Spotify.
- **This Computer's Players**: On Linux, the desktop app can follow a local media player (MPRIS) instead of Spotify, with no Spotify account. The server writes the join code it needs to its log.
- **Playback Controls**: Play/pause, skip, seek, shuffle, repeat, and volume from any display (Spotify Premium required).
- **Cross-Platform Client**: Uno Platform application supporting WebAssembly (modern web browsers and smart TVs) alongside native Linux, Windows, and macOS desktop targets.
- **Dynamic Theming**: Extracts complementary palettes and ambient gradients from active album artwork in real time, alongside fixed themes.
- **Audio Visualizer**: Tracks without lyrics show a visualizer on the lyrics stage that moves only with real audio levels, in three styles (Vortex, Prism, Skyline). Any track with lyrics can swap them for it too.
- **Self-Hosted and Private**: Zero third-party telemetry. User tokens are encrypted at rest using ASP.NET Core Data Protection.

---

## Architecture

The solution follows Clean Architecture principles across five projects:

| Layer | Project | Description |
| :--- | :--- | :--- |
| **Core Domain** | `src/Cantus.Core` | Domain models (`PlaybackState`, `LyricLine`), LRC parser, and service contracts. |
| **Infrastructure** | `src/Cantus.Infrastructure` | Spotify PKCE authentication and player API, LRCLIB and NetEase lyrics providers, SQLite caching, and token encryption. |
| **Server Engine** | `src/Cantus.Server` | ASP.NET Core host, SignalR `PlaybackHub`, adaptive polling monitor, and REST APIs. |
| **Client Presentation** | `src/Cantus.Client` | Uno Platform application targeting WebAssembly and the Skia desktop runtime. |
| **Source Generators** | `src/Cantus.Generators` | Roslyn source generator for compile-time method tracing (`[TraceLog]`). |

---

## Prerequisites

### Containerized Deployment
- Docker Engine 24.0 or later
- Docker Compose v2.0 or later

### Local Development
- .NET 10 SDK (version 10.0.100 or later)
- WebAssembly workload, used to build the web client:
  ```bash
  dotnet workload install wasm-tools
  ```
- A Spotify Developer app (free) for its Client ID

---

## Quickstart with Docker

### 1. Create Compose Configuration

Create a `docker-compose.yml` file:

```yaml
services:
  cantus:
    image: ghcr.io/jav76/cantus:latest
    container_name: cantus
    restart: unless-stopped
    ports:
      - "5000:5000"
    environment:
      - Spotify__ClientId=your_spotify_client_id_here
      - CANTUS_HOST_URL=http://127.0.0.1:5000
      - ASPNETCORE_ENVIRONMENT=Production
      # Optional: your own join code for this computer's players on the Linux desktop app.
      # Without it, the server generates one and writes it to its log (from v0.9.0;
      # on v0.8.0, also set LocalSessions__Enabled=true).
      # - LocalSessions__JoinCode=choose-a-long-code
    volumes:
      - cantus_data:/app/data

volumes:
  cantus_data:
    name: cantus_data
```

### 2. Start the Service

```bash
docker compose up -d
```

Access the web interface at `http://127.0.0.1:5000` (or your configured `CANTUS_HOST_URL`). Spotify rejects `http://localhost` redirect URIs, so use `127.0.0.1` for local access and HTTPS for any other address. See the [Self-Hosting Guide](https://cantus.docs.jav26122.net/operator-guide/self-hosting/) for remote and reverse-proxy setups.

Standalone server binaries for Linux, macOS, and Windows are also attached to each [release](https://github.com/jav76/Cantus/releases).

---

## Spotify Developer Setup

Cantus needs a registered Spotify Developer app to call the Spotify Web API.

1. Navigate to the [Spotify Developer Dashboard](https://developer.spotify.com/dashboard) and log in.
2. Select **Create App** and specify an application name and description.
3. In **Redirect URIs**, add the callback endpoints for your instance:
   - Local: `http://127.0.0.1:5000/api/auth/spotify/callback` (Spotify does not accept `localhost`)
   - Production: `https://cantus.yourdomain.com/api/auth/spotify/callback`
4. Select **Web API** under the requested APIs.
5. Save the configuration and copy the generated **Client ID** into `Spotify__ClientId`.

Cantus uses the OAuth 2.0 PKCE flow, so no Client Secret is needed. Details: [Spotify App Setup](https://cantus.docs.jav26122.net/operator-guide/spotify-setup/).

Spotify limits an app in Development Mode to 5 users, and its owner needs Premium. Users beyond that can sign in with their own Spotify app from the **Connect Spotify** screen; see [Users' own Spotify apps](https://cantus.docs.jav26122.net/operator-guide/spotify-setup/#5-users-own-spotify-apps).

---

## Configuration Reference

Cantus is configured through environment variables or `appsettings.json`. The most common settings:

| Variable | Required | Default | Description |
| :--- | :---: | :---: | :--- |
| `Spotify__ClientId` | Recommended | None | 32-character Client ID of the server's Spotify app. When unset, users sign in with their own Spotify app. |
| `Spotify__AllowUserClientIds` | No | Unset | Lets users sign in with their own Spotify app. Unset means only when `Spotify__ClientId` is unset. |
| `CANTUS_HOST_URL` | Recommended | Unset | Public URL used to build the Spotify OAuth callback. When unset, Cantus uses the request's address. |
| `ASPNETCORE_ENVIRONMENT` | No | `Production` | ASP.NET Core environment profile (`Production` or `Development`). |
| `LocalSessions__Enabled` | No | `true` (v0.8.0: `false`) | Lets the Linux desktop app follow this computer's media players (Local Sessions) with no Spotify account. |
| `LocalSessions__JoinCode` | No | Generated (v0.8.0: none) | Code needed to create a Local Session (8+ characters). When unset, the server generates one, saves it in its data folder and writes it to the log at each start. |
| `DATA_DIR` | No | `/app/data` if it exists | Parent directory of the Data Protection key ring (`keys/`). The database path is set by `ConnectionStrings__CantusDatabase`. |
| `ConnectionStrings__CantusDatabase` | No | `Data Source=/app/data/cantus.db` (container) | SQLite connection string. |
| `Lrclib__BaseUrl` | No | `https://lrclib.net` | Base endpoint for external LRCLIB lyrics lookups. |
| `Netease__Enabled` | No | `true` | Enables the NetEase lyrics fallback. Set `false` to use LRCLIB only. |
| `CANTUS_LOG_CONFIGURATION` | No | `none` | Log verbosity profile: `none`, `debug`, or `trace`. |
| `SongLookup__ExternalSearchEnabled` | No | `true` | Lets song lookups send lyric fragments to NetEase and LRCLIB. Set `false` to search only the local lyrics library. |
| `PlaybackPoller__ActivePollIntervalMs` | No | `4000` | Baseline Spotify polling cadence (ms) during active playback. |

See the [Configuration Reference](https://cantus.docs.jav26122.net/reference/configuration/) for every option.

### Persistent Data Layout

Mount `/app/data` to persistent storage to preserve user sessions and cached lyrics:
- `/app/data/cantus.db`: SQLite database storing user sessions, paired Displays, track offsets, lyrics overrides, and cached lyrics.
- `/app/data/keys/`: Cryptographic key ring used by ASP.NET Core Data Protection to encrypt tokens at rest. Back it up with the database.

---

## Lyrics Providers

Cantus checks its SQLite cache first, then asks the providers in order:

1. **LRCLIB** ([lrclib.net](https://lrclib.net)): the primary provider, always on.
2. **NetEase Cloud Music**: the fallback. It is asked when LRCLIB has no lyrics or only line-timed ones, and its word-timed lyrics win when it has them. It uses an unofficial API.

To use LRCLIB only, set `Netease__Enabled=false` (or `"Netease": { "Enabled": false }` in `appsettings.json`). See the [configuration reference](https://cantus.docs.jav26122.net/reference/configuration/) for all provider options.

---

## Building and Development

### Solution Build

```bash
git clone https://github.com/jav76/Cantus.git
cd Cantus
dotnet restore Cantus.slnx
dotnet build Cantus.slnx
```

### Running Test Suites

```bash
dotnet test Cantus.slnx
```

### Running the Server Locally

```bash
export Spotify__ClientId=your_spotify_client_id_here
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/Cantus.Server/Cantus.Server.csproj
```

Then open `http://127.0.0.1:5000`. Without `ASPNETCORE_ENVIRONMENT=Development`, the server runs as Production and stores its database at `/app/data/cantus.db`.

### Running the Desktop Client

```bash
dotnet run --project src/Cantus.Client/Cantus.Client/Cantus.Client.csproj -f net10.0-desktop
```

On first launch it asks for the server address; skip to use `http://127.0.0.1:5000`. Change it later under **Server** in the settings, or add `-- --server-url <address>` to override it for one launch. To follow this computer's players instead of Spotify, enter the join code from the server's log, or set `CANTUS_LOCAL_JOIN_CODE` to prefill it.

### Publishing the WebAssembly Client

```bash
dotnet publish src/Cantus.Client/Cantus.Client/Cantus.Client.csproj -f net10.0-browserwasm -c Release -o ./wasm_dist
```

The site is in `./wasm_dist/wwwroot`. Copy its contents into `src/Cantus.Server/wwwroot` to serve it from a local server.

### Packaging Linux AppImage

```bash
./packaging/publish-desktop.sh linux-x64 1.0.0 ./publish
./packaging/linux/build-appimage.sh ./publish ./artifacts 1.0.0
```

`publish-desktop.sh` builds the desktop bundle for any runtime identifier: the app, the server it can run on this computer, and the one .NET runtime they share. The AppImage leaves the server out.

---

## Usage

1. Open Cantus in a web browser or launch the desktop client.
2. Select **Connect Spotify** to complete the one-time PKCE sign-in.
3. Start playback on any Spotify device (phone, desktop, speaker, or web player).
4. Lyrics scroll automatically in synchronization with active playback.
5. If lyrics run early or late, use the **Sync offset** buttons (±0.1 s / ±0.5 s) for the current track, or <kbd>[</kbd> / <kbd>]</kbd> to change this device's latency compensation by 50 ms. Per-track offsets are stored in the database.
6. Select **Find Song** in the header to look up a song by a lyric line you remember, then play or queue it.

---

## Documentation

Guides, architecture deep dives, and API references are available at:

[https://cantus.docs.jav26122.net](https://cantus.docs.jav26122.net)

- [User Guide](https://cantus.docs.jav26122.net/user-guide/)
- [Operator Guide & Self-Hosting](https://cantus.docs.jav26122.net/operator-guide/self-hosting/)
- [Architecture Overview](https://cantus.docs.jav26122.net/architecture/overview/)
- [NTP Clock Synchronization Architecture](https://cantus.docs.jav26122.net/architecture/ntp-clock-sync/)
- [Adaptive Polling Engine Architecture](https://cantus.docs.jav26122.net/architecture/adaptive-polling/)
- [SignalR PlaybackHub Protocol Reference](https://cantus.docs.jav26122.net/reference/signalr-api/)
- [REST API Reference](https://cantus.docs.jav26122.net/reference/rest-api/)
- [Configuration Reference](https://cantus.docs.jav26122.net/reference/configuration/)
- [Contributing Guide](https://cantus.docs.jav26122.net/contributing/) (or see [CONTRIBUTING.md](CONTRIBUTING.md))

---

## Screenshots

| Karaoke Word-Level Sync | Fixed Dark Theme |
| :---: | :---: |
| ![Cantus karaoke mode highlighting active lyric progress with dynamic album-art theming](docs/screenshots/Cantus_screenshot2.png) | ![Cantus displaying synchronized lyrics with a fixed monochrome dark theme](docs/screenshots/Cantus_screenshot3.png) |

| Dynamic Album-Art Theming | Full-Screen Kiosk Mode |
| :---: | :---: |
| ![Cantus adapting its palette and ambient backdrop to the active album artwork](docs/screenshots/Cantus_screenshot4.png) | ![Cantus in full-screen kiosk mode with synchronized lyrics and a compact bottom playback bar](docs/screenshots/Cantus_screenshot5.png) |

---

## Contributing

Community contributions are welcome! See the [Contributing Guide](CONTRIBUTING.md) and the [Development Documentation](https://cantus.docs.jav26122.net/contributing/) for setup, coding standards, and the pull request process.

---

## License

This project is licensed under the terms of the [MIT License](LICENSE).
