using System.Collections.Concurrent;
using Cantus.Core.Interfaces;
using Cantus.Core.Logging;
using Cantus.Core.Models;
using Cantus.Server.Hubs;
using Cantus.Server.Models;
using Microsoft.AspNetCore.SignalR;

namespace Cantus.Server.Services;

public sealed class PlaybackUpdateApplier : IPlaybackUpdateApplier
{
    public const string STATUS_LOCAL_PLAYING = "Local (Playing)";
    public const string STATUS_LOCAL_PAUSED = "Local (Paused)";
    public const string STATUS_LOCAL_IDLE = "Local (Idle)";
    public const string STATUS_PUBLISHER_OFFLINE = "Publisher offline";

    private readonly IPlaybackSessionRegistry _registry;
    private readonly IHubContext<PlaybackHub, IPlaybackClient> _hubContext;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PlaybackUpdateApplier> _logger;
    private readonly ConcurrentDictionary<string, string> _lastTrackIdBySession = new(StringComparer.Ordinal);

    public PlaybackUpdateApplier(
        IPlaybackSessionRegistry registry,
        IHubContext<PlaybackHub, IPlaybackClient> hubContext,
        TimeProvider timeProvider,
        ILogger<PlaybackUpdateApplier> logger)
    {
        _registry = registry;
        _hubContext = hubContext;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task ApplyAsync(
        PlaybackUpdate update,
        ILyricsProvider lyricsProvider,
        ILyricsCacheRepository lyricsCache,
        CancellationToken cancellationToken = default)
    {
        string sessionId = update.SessionId;
        PlaybackState state = update.State;
        IPlaybackClient viewers = _hubContext.Clients.Viewers(sessionId);

        if (state.CurrentTrack is not { } track)
        {
            _lastTrackIdBySession.TryRemove(sessionId, out _);
            cancellationToken.ThrowIfCancellationRequested();
            _registry.UpdateUserState(sessionId, update.DisplayName, null, null, 0);

            await viewers.ReceivePlaybackState(state.ToDto(sessionId, update.DisplayName));
            await viewers.ReceiveDiagnostics(CreateDiagnostics(sessionId, update.DisplayName, STATUS_LOCAL_IDLE));
            return;
        }

        // Pushed updates detect a track change in any play state, so a player paused on a new
        // track still gets its lyrics.
        bool trackChanged = !_lastTrackIdBySession.TryGetValue(sessionId, out string? previousTrackId)
            || !string.Equals(previousTrackId, track.Id, StringComparison.Ordinal);

        if (trackChanged)
        {
            _logger.LogInformation(
                "Track changed for Session {SessionRef}: {Artist} - {Title}",
                SessionLogRef.For(sessionId),
                track.Artist,
                track.Title);

            SyncedLyrics? lyrics = update.AllowLyricsFetch
                ? await FetchLyricsAsync(track, lyricsProvider, sessionId, cancellationToken)
                : null;
            int trackOffset = await lyricsCache.GetTrackOffsetAsync(track.Id, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            _lastTrackIdBySession[sessionId] = track.Id;
            _registry.UpdateUserState(sessionId, update.DisplayName, state, lyrics, trackOffset);

            await viewers.ReceiveLyrics(track.ToLyricsDto(lyrics));
            await viewers.ReceiveTrackOffset(new TrackOffsetDto { TrackId = track.Id, OffsetMs = trackOffset });
        }
        else
        {
            // Keeps the lyrics and offset the snapshot holds now, so an override or offset set
            // since the last update is not reverted.
            cancellationToken.ThrowIfCancellationRequested();
            _registry.UpdateUserPlayback(sessionId, update.DisplayName, state);
        }

        await viewers.ReceivePlaybackState(state.ToDto(sessionId, update.DisplayName));
        await viewers.ReceiveDiagnostics(CreateDiagnostics(
            sessionId,
            update.DisplayName,
            state.IsPlaying ? STATUS_LOCAL_PLAYING : STATUS_LOCAL_PAUSED));
    }

    public async Task MarkPublisherOfflineAsync(
        string sessionId,
        string displayName,
        CancellationToken cancellationToken = default)
    {
        UserPlaybackSnapshot? snapshot = _registry.GetUserState(sessionId);
        IPlaybackClient viewers = _hubContext.Clients.Viewers(sessionId);

        if (snapshot?.PlaybackState is { CurrentTrack: not null } state)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            PlaybackState frozen = state with
            {
                IsPlaying = false,
                Progress = ProjectProgress(state, now),
                TimestampUtc = now
            };

            cancellationToken.ThrowIfCancellationRequested();
            _registry.UpdateUserPlayback(sessionId, snapshot.DisplayName, frozen);
            await viewers.ReceivePlaybackState(frozen.ToDto(sessionId, snapshot.DisplayName));
            displayName = snapshot.DisplayName;
        }

        await viewers.ReceiveDiagnostics(CreateDiagnostics(sessionId, displayName, STATUS_PUBLISHER_OFFLINE));
    }

    public async Task RefetchLyricsAsync(
        string sessionId,
        string trackId,
        ILyricsProvider lyricsProvider,
        ILyricsCacheRepository lyricsCache,
        CancellationToken cancellationToken = default)
    {
        if (SnapshotOnTrack(sessionId, trackId)?.PlaybackState?.CurrentTrack is not { } track)
        {
            return;
        }

        SyncedLyrics? lyrics = await FetchLyricsAsync(track, lyricsProvider, sessionId, cancellationToken);
        int trackOffset = await lyricsCache.GetTrackOffsetAsync(trackId, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        if (SnapshotOnTrack(sessionId, trackId) is not { } snapshot)
        {
            return;
        }

        _registry.UpdateUserState(sessionId, snapshot.DisplayName, snapshot.PlaybackState, lyrics, trackOffset);

        IPlaybackClient viewers = _hubContext.Clients.Viewers(sessionId);
        await viewers.ReceiveLyrics(track.ToLyricsDto(lyrics));
        await viewers.ReceiveTrackOffset(new TrackOffsetDto { TrackId = trackId, OffsetMs = trackOffset });
    }

    public async Task ApplyCoverArtAsync(
        string sessionId,
        string trackId,
        string artUrl,
        CancellationToken cancellationToken = default)
    {
        if (SnapshotOnTrack(sessionId, trackId) is not { PlaybackState: { CurrentTrack: { AlbumArtUrl: null } track } state } snapshot)
        {
            return;
        }

        PlaybackState withArt = state with { CurrentTrack = track with { AlbumArtUrl = artUrl } };

        cancellationToken.ThrowIfCancellationRequested();
        _registry.UpdateUserPlayback(sessionId, snapshot.DisplayName, withArt);
        await _hubContext.Clients.Viewers(sessionId)
            .ReceivePlaybackState(withArt.ToDto(sessionId, snapshot.DisplayName));
    }

    public void Forget(string sessionId)
    {
        _lastTrackIdBySession.TryRemove(sessionId, out _);
    }

    private UserPlaybackSnapshot? SnapshotOnTrack(string sessionId, string trackId) =>
        _registry.GetUserState(sessionId) is { PlaybackState.CurrentTrack.Id: { } currentTrackId } snapshot
            && string.Equals(currentTrackId, trackId, StringComparison.Ordinal)
            ? snapshot
            : null;

    private static TimeSpan ProjectProgress(PlaybackState state, DateTimeOffset now)
    {
        TimeSpan progress = state.Progress;
        if (state.IsPlaying && now > state.TimestampUtc)
        {
            progress += now - state.TimestampUtc;
        }

        TimeSpan duration = state.CurrentTrack?.Duration ?? TimeSpan.Zero;
        return duration > TimeSpan.Zero && progress > duration ? duration : progress;
    }

    private async Task<SyncedLyrics?> FetchLyricsAsync(
        TrackInfo track,
        ILyricsProvider lyricsProvider,
        string sessionId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await lyricsProvider.GetLyricsAsync(track, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Lyrics lookup failed for Session {SessionRef}; broadcasting the track without lyrics",
                SessionLogRef.For(sessionId));
            return null;
        }
    }

    private DiagnosticsDto CreateDiagnostics(string sessionId, string displayName, string status)
    {
        return new DiagnosticsDto
        {
            ConnectedClients = _registry.ConnectedClientsCount,
            AuthorizedSessions = 1,
            PollerStatus = status,
            ActiveUserId = sessionId,
            ActiveUserName = displayName,
            ServerTimeUtc = _timeProvider.GetUtcNow()
        };
    }
}
