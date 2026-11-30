using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Cantus.Core.Logging;
using Cantus.Core.Models;
using Microsoft.AspNetCore.SignalR.Client;

namespace Cantus.Client.Services;

[TraceLog]
public interface ISignalRPlaybackClient : IAsyncDisposable
{
    TimeSpan ReconnectInterval { get; set; }
    long RttMs { get; }
    long ClockOffsetMs { get; }

    /// <summary>False until the first clock-sync sample, while <see cref="ClockOffsetMs"/> is still a guess of 0.</summary>
    bool IsClockSynced { get; }
    string TransportType { get; }
    HubConnectionState State { get; }
    string ClientId { get; }
    string? SessionToken { get; set; }
    string? DisplayToken { get; set; }
    string? ConnectionId { get; }
    string ServerBaseUrl { get; }

    event Action<string>? ConnectionStateChanged;

    /// <summary>Raised after every new hub connection, including automatic reconnects.</summary>
    event Action? Connected;
    event Action<PlaybackStatePayload>? PlaybackStateReceived;
    event Action<LyricsPayload>? LyricsReceived;
    event Action<TrackOffsetPayload>? TrackOffsetReceived;
    event Action<IReadOnlyList<AuthorizedSessionPayload>>? SessionsReceived;
    event Action<AuthorizedSessionPayload>? AuthSessionReceived;
    event Action<string>? SessionRevoked;
    event Action<DiagnosticsPayload>? DiagnosticsReceived;
    event Action<DisplayPairedPayload>? DisplayPaired;
    event Action<string>? DisplayRevoked;

    /// <summary>The server matched the credential this connection presented to no Session or Display.</summary>
    event Action? CredentialRejected;

    /// <summary>The owner's Display list changed on the server; fetch it again.</summary>
    event Action? DisplaysChanged;

    /// <summary>Seek bar VU meter levels, 0..255 per band, relayed from another of the owner's devices.</summary>
    event Action<byte[]>? VuLevelsReceived;

    /// <summary>Whether any of the owner's devices is showing relayed VU meter levels.</summary>
    event Action<bool>? VuLevelsDemandChanged;

    Task StartAsync(CancellationToken cancellationToken = default);
    Task<bool> TryConnectAsync(CancellationToken cancellationToken = default);
    Task SyncClockAsync();
    Task SetTrackOffsetAsync(string trackId, int offsetMs);
    Task<PlayerCommandResult> SendPlayerCommandAsync(string command);
    Task<PlayerCommandResult> SetPlayerVolumeAsync(int volumePercent);
    Task<PlayerCommandResult> SeekPlaybackAsync(long positionMs);
    Task<PlayerCommandResult> SetShuffleAsync(bool enabled);
    Task<PlayerCommandResult> SetRepeatAsync(string repeatMode);
    /// <summary>
    /// Hub <c>PublishLocalPlayback</c>. Returns a <see cref="Cantus.Client.LocalPlayback.LocalPublishResult"/>
    /// value: the server's code, or NotConnected when the call did not reach it.
    /// </summary>
    Task<int> PublishLocalPlaybackAsync(LocalPlaybackUpdatePayload update);
    Task SubscribeToUserAsync([Redact] string? userId);
    Task ReportVisibilityAsync(bool isVisible);
    Task RefreshPlaybackAsync();

    /// <summary>Hub <c>SetVuMeterListening</c>. Does nothing while disconnected; the caller re-sends on <see cref="Connected"/>.</summary>
    Task SetVuMeterListeningAsync(bool isListening);

    /// <summary>Hub <c>PublishVuLevels</c>, sent without waiting for a reply. Failures are dropped.</summary>
    Task PublishVuLevelsAsync(byte[] bands);
    Task LogoutAsync();
    Task ReconnectWithTokenAsync([Redact] string? sessionToken);

    /// <summary>
    /// Replaces the Display token (null drops it) and opens a new hub connection with it.
    /// A non-null token also discards any held Session token, which the server has already rejected.
    /// </summary>
    Task ReconnectWithDisplayTokenAsync([Redact] string? displayToken);
}
