using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Cantus.Client.LocalPlayback;
using Cantus.Core.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cantus.Client.Services;

public sealed class TrackInfoPayload
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("artist")]
    public string Artist { get; set; } = string.Empty;

    [JsonPropertyName("album")]
    public string? Album { get; set; }

    [JsonPropertyName("albumArtUrl")]
    public string? AlbumArtUrl { get; set; }

    [JsonPropertyName("durationMs")]
    public long DurationMs { get; set; }

    [JsonPropertyName("isExplicit")]
    public bool IsExplicit { get; set; }
}

public sealed class PlaybackStatePayload
{
    public const string SOURCE_SPOTIFY = "Spotify";
    public const string SOURCE_LOCAL = "Local";

    [JsonPropertyName("currentTrack")]
    public TrackInfoPayload? CurrentTrack { get; set; }

    [JsonPropertyName("progressMs")]
    public long ProgressMs { get; set; }

    [JsonPropertyName("isPlaying")]
    public bool IsPlaying { get; set; }

    [JsonPropertyName("timestampUtc")]
    public DateTimeOffset TimestampUtc { get; set; }

    [JsonPropertyName("deviceName")]
    public string? DeviceName { get; set; }

    [JsonPropertyName("volumePercent")]
    public int? VolumePercent { get; set; }

    [JsonPropertyName("isShuffled")]
    public bool IsShuffled { get; set; }

    [JsonPropertyName("repeatMode")]
    public string RepeatMode { get; set; } = "off";

    [JsonPropertyName("activeUserId")]
    public string? ActiveUserId { get; set; }

    [JsonPropertyName("activeUserDisplayName")]
    public string? ActiveUserDisplayName { get; set; }

    /// <summary><see cref="SOURCE_SPOTIFY"/> or <see cref="SOURCE_LOCAL"/>: where this update came from.</summary>
    [JsonPropertyName("source")]
    public string Source { get; set; } = SOURCE_SPOTIFY;

    /// <summary>The followed local player's controls; null for Spotify.</summary>
    [JsonPropertyName("capabilities")]
    public PlayerCapabilitiesPayload? Capabilities { get; set; }
}

public sealed class LyricLinePayload
{
    [JsonPropertyName("timestampMs")]
    public long TimestampMs { get; set; }

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    /// <summary>Real per-word timing, or null when the line only has line-level timing.</summary>
    [JsonPropertyName("syllables")]
    public List<LyricSyllablePayload>? Syllables { get; set; }
}

public sealed class LyricSyllablePayload
{
    [JsonPropertyName("timestampMs")]
    public long TimestampMs { get; set; }

    [JsonPropertyName("durationMs")]
    public long DurationMs { get; set; }

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;
}

public sealed class LyricsPayload
{
    [JsonPropertyName("trackId")]
    public string TrackId { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("artist")]
    public string Artist { get; set; } = string.Empty;

    [JsonPropertyName("album")]
    public string? Album { get; set; }

    [JsonPropertyName("isSynced")]
    public bool IsSynced { get; set; }

    [JsonPropertyName("isInstrumental")]
    public bool IsInstrumental { get; set; }

    [JsonPropertyName("lines")]
    public List<LyricLinePayload> Lines { get; set; } = new();

    [JsonPropertyName("plainLyrics")]
    public string? PlainLyrics { get; set; }
}

public sealed class TrackOffsetPayload
{
    [JsonPropertyName("trackId")]
    public string TrackId { get; set; } = string.Empty;

    [JsonPropertyName("offsetMs")]
    public int OffsetMs { get; set; }
}

public sealed class DiagnosticsPayload
{
    [JsonPropertyName("connectedClients")]
    public int ConnectedClients { get; set; }

    [JsonPropertyName("authorizedSessions")]
    public int AuthorizedSessions { get; set; }

    [JsonPropertyName("pollerStatus")]
    public string PollerStatus { get; set; } = "Idle";

    [JsonPropertyName("activePollIntervalMs")]
    public int ActivePollIntervalMs { get; set; }

    [JsonPropertyName("activeUserId")]
    public string? ActiveUserId { get; set; }

    [JsonPropertyName("activeUserName")]
    public string? ActiveUserName { get; set; }

    [JsonPropertyName("serverTimeUtc")]
    public DateTimeOffset ServerTimeUtc { get; set; }
}

public sealed class AuthorizedSessionPayload
{
    public const string KIND_SPOTIFY = "Spotify";
    public const string KIND_LOCAL = "Local";

    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>Null for a Local Session.</summary>
    [JsonPropertyName("spotifyUserId")]
    public string? SpotifyUserId { get; set; }

    /// <summary><see cref="KIND_SPOTIFY"/> or <see cref="KIND_LOCAL"/>.</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = KIND_SPOTIFY;

    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonPropertyName("email")]
    public string? Email { get; set; }

    [JsonPropertyName("profileImageUrl")]
    public string? ProfileImageUrl { get; set; }

    [JsonPropertyName("isCurrentlyPlaying")]
    public bool IsCurrentlyPlaying { get; set; }

    [JsonPropertyName("createdAtUtc")]
    public DateTimeOffset CreatedAtUtc { get; set; }

    [JsonPropertyName("updatedAtUtc")]
    public DateTimeOffset UpdatedAtUtc { get; set; }

    [JsonIgnore]
    public Microsoft.UI.Xaml.Visibility PlayingVisibility =>
        IsCurrentlyPlaying ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    [JsonIgnore]
    public bool IsLocal => string.Equals(Kind, KIND_LOCAL, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// <c>ReceiveDisplayPaired</c>: the new Display token, sent once to the connection that
/// requested the pairing.
/// </summary>
public sealed class DisplayPairedPayload
{
    [JsonPropertyName("pairingId")]
    public string PairingId { get; set; } = string.Empty;

    [JsonPropertyName("displayId")]
    public string DisplayId { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("token")]
    public string Token { get; set; } = string.Empty;

    public override string ToString() =>
        $"DisplayPairedPayload {{ PairingId = {PairingId}, DisplayId = {DisplayId}, Name = {Name}, Token = [REDACTED] }}";
}

public sealed class ClockSyncResponsePayload
{
    [JsonPropertyName("clientSendTimeMs")]
    public long ClientSendTimeMs { get; set; }

    [JsonPropertyName("serverReceiveTimeMs")]
    public long ServerReceiveTimeMs { get; set; }

    [JsonPropertyName("serverSendTimeMs")]
    public long ServerSendTimeMs { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(TrackInfoPayload))]
[JsonSerializable(typeof(PlaybackStatePayload))]
[JsonSerializable(typeof(LyricLinePayload))]
[JsonSerializable(typeof(LyricSyllablePayload))]
[JsonSerializable(typeof(LyricsPayload))]
[JsonSerializable(typeof(TrackOffsetPayload))]
[JsonSerializable(typeof(DiagnosticsPayload))]
[JsonSerializable(typeof(AuthorizedSessionPayload))]
[JsonSerializable(typeof(List<AuthorizedSessionPayload>))]
[JsonSerializable(typeof(ClockSyncResponsePayload))]
[JsonSerializable(typeof(DisplayPairedPayload))]
[JsonSerializable(typeof(DisplayPairingRequestPayload))]
[JsonSerializable(typeof(DisplayPairingCodePayload))]
[JsonSerializable(typeof(DisplayInfoPayload))]
[JsonSerializable(typeof(List<DisplayInfoPayload>))]
[JsonSerializable(typeof(DisplayApprovalRequestPayload))]
[JsonSerializable(typeof(DisplayRenameRequestPayload))]
[JsonSerializable(typeof(LyricsCandidatesPayload))]
[JsonSerializable(typeof(LyricsOverrideRequestPayload))]
[JsonSerializable(typeof(SongLookupSearchRequestPayload))]
[JsonSerializable(typeof(SongLookupResponsePayload))]
[JsonSerializable(typeof(SongGuessPayload))]
[JsonSerializable(typeof(SongLookupProviderPayload))]
[JsonSerializable(typeof(SongLookupPlayRequestPayload))]
[JsonSerializable(typeof(SongLookupPlayResponsePayload))]
[JsonSerializable(typeof(SongLookupErrorPayload))]
[JsonSerializable(typeof(SpotifySetupInfoPayload))]
[JsonSerializable(typeof(LocalPlaybackUpdatePayload))]
[JsonSerializable(typeof(PlayerCapabilitiesPayload))]
[JsonSerializable(typeof(LocalSessionRequestPayload))]
[JsonSerializable(typeof(ApiErrorPayload))]
[JsonSerializable(typeof(byte[]))]
public partial class CantusJsonContext : JsonSerializerContext
{
}

public sealed class SignalRPlaybackClient : ISignalRPlaybackClient
{
    private static readonly ILogger<SignalRPlaybackClient> _logger =
        ClientLoggingManager.CreateLogger<SignalRPlaybackClient>();

    private HubConnection? _connection;
    private Timer? _clockSyncTimer;
    private Timer? _reconnectPollerTimer;
    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private readonly string? _configuredServerUrl;
    private bool _isDisposed;

    private readonly ClockOffsetEstimator _clockOffset = new();

    public string ClientId { get; } = Guid.NewGuid().ToString("N");
    public TimeSpan ReconnectInterval { get; set; } = TimeSpan.FromSeconds(5);
    public long RttMs => _clockOffset.RttMs;
    public long ClockOffsetMs => _clockOffset.ClockOffsetMs;
    public bool IsClockSynced => _clockOffset.IsClockSynced;
    public string TransportType { get; private set; } = "Unknown";
    public HubConnectionState State => _connection?.State ?? HubConnectionState.Disconnected;
    public string? ConnectionId => _connection?.ConnectionId;

    public event Action<string>? ConnectionStateChanged;
    public event Action? Connected;
    public event Action<PlaybackStatePayload>? PlaybackStateReceived;
    public event Action<LyricsPayload>? LyricsReceived;
    public event Action<TrackOffsetPayload>? TrackOffsetReceived;
    public event Action<IReadOnlyList<AuthorizedSessionPayload>>? SessionsReceived;
    public event Action<AuthorizedSessionPayload>? AuthSessionReceived;
    public event Action<string>? SessionRevoked;
    public event Action<DiagnosticsPayload>? DiagnosticsReceived;
    public event Action<DisplayPairedPayload>? DisplayPaired;
    public event Action<string>? DisplayRevoked;
    public event Action? CredentialRejected;
    public event Action? DisplaysChanged;
    public event Action<byte[]>? VuLevelsReceived;
    public event Action<bool>? VuLevelsDemandChanged;

    internal void RaiseLyricsReceived(LyricsPayload payload)
    {
        LyricsReceived?.Invoke(payload);
    }

    internal void RaisePlaybackStateReceived(PlaybackStatePayload payload)
    {
        PlaybackStateReceived?.Invoke(payload);
    }

    internal void RaiseSessionsReceived(IReadOnlyList<AuthorizedSessionPayload> sessions)
    {
        SessionsReceived?.Invoke(sessions);
    }

    internal void RaiseAuthSessionReceived(AuthorizedSessionPayload payload)
    {
        AuthSessionReceived?.Invoke(payload);
    }

    internal void RaiseSessionRevoked(string userId)
    {
        SessionRevoked?.Invoke(userId);
    }

    public string? SessionToken { get; set; }

    public string? DisplayToken { get; set; }

    /// <summary>Where the desktop heads persist the Session token. Null uses the per-user app data folder.</summary>
    internal string? SessionFilePath { get; }

    /// <summary>The token the next hub connection presents through the access token factory.</summary>
    internal string? ConnectionCredential => SelectConnectionCredential(SessionToken, DisplayToken);

    private bool HoldsCredential => ConnectionCredential is not null;

    private bool RegistersForSignIn => ShouldRegisterForSignIn(SessionToken, DisplayToken);

    /// <summary>
    /// Every connection except a Display's joins the sign-in handoff, so a Spotify sign-in started
    /// while holding a Session (for example a Local one, or another account) still reaches this client.
    /// The server refuses the registration from a Display connection.
    /// </summary>
    internal static bool ShouldRegisterForSignIn(string? sessionToken, string? displayToken) =>
        !string.IsNullOrWhiteSpace(sessionToken) || string.IsNullOrWhiteSpace(displayToken);

    /// <summary>
    /// A handed-off Session replaces the connection's credential unless it is the one already held,
    /// so a sign-in that completes as another account (or over a Local Session) switches this client.
    /// </summary>
    internal static bool ShouldReconnectForAuthSession(string? currentSessionToken, string newSessionId) =>
        !string.Equals(newSessionId, currentSessionToken, StringComparison.Ordinal);

    /// <summary>
    /// A Session wins over a Display token, matching the server's credential order. Null means
    /// the connection is anonymous and registers for the sign-in handoff instead.
    /// </summary>
    internal static string? SelectConnectionCredential(string? sessionToken, string? displayToken)
    {
        if (!string.IsNullOrWhiteSpace(sessionToken))
        {
            return sessionToken;
        }

        return string.IsNullOrWhiteSpace(displayToken) ? null : displayToken;
    }

    public SignalRPlaybackClient(
        string? serverUrl = null,
        string? sessionToken = null,
        TimeSpan? reconnectInterval = null,
        string? sessionFilePath = null)
    {
        _configuredServerUrl = serverUrl;
        SessionFilePath = sessionFilePath;
        SessionToken = sessionToken ?? LoadPersistedSessionToken();

        // Web session handoff: a ?auth=<session-id> query parameter (the same value the
        // OAuth callback deep-links to the desktop client) authenticates this browser
        // without re-running OAuth - e.g. opening the app on a phone or second device.
        // EnsureConnectionBuilt strips the parameter from the URL before connecting.
        if (string.IsNullOrWhiteSpace(SessionToken))
        {
            string authQueryToken = WasmInterop.GetAuthQueryParameter();
            if (!string.IsNullOrWhiteSpace(authQueryToken) && !IsReservedAuthQueryValue(authQueryToken))
            {
                SessionToken = authQueryToken;
            }
        }
        if (reconnectInterval.HasValue)
        {
            ReconnectInterval = reconnectInterval.Value;
        }
    }

    /// <summary>
    /// <c>?auth=success</c> and <c>?auth=error</c> are sign-in outcomes that older server pages
    /// link to, never a session id, so they must not be sent as a credential.
    /// </summary>
    internal static bool IsReservedAuthQueryValue(string value) =>
        value.Equals("success", StringComparison.OrdinalIgnoreCase)
        || value.Equals("error", StringComparison.OrdinalIgnoreCase);

    private string GetSessionFilePath()
    {
#if __WASM__
        return string.Empty;
#else
        if (!string.IsNullOrWhiteSpace(SessionFilePath))
        {
            return SessionFilePath;
        }

        return GetDefaultSessionFilePath();
#endif
    }

#if !__WASM__
    private static string GetDefaultSessionFilePath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string cantusDir = System.IO.Path.Combine(appData, "Cantus");
        System.IO.Directory.CreateDirectory(cantusDir);
        return System.IO.Path.Combine(cantusDir, "session.txt");
    }
#endif

    /// <summary>
    /// Deletes the Session token saved on this device without telling the server. For use before a
    /// client is built, when the token belongs to a server the app no longer points at.
    /// </summary>
    public static void ForgetPersistedSession(string? sessionFilePath = null)
    {
#if !__WASM__
        try
        {
            string path = string.IsNullOrWhiteSpace(sessionFilePath) ? GetDefaultSessionFilePath() : sessionFilePath;
            if (System.IO.File.Exists(path))
            {
                System.IO.File.Delete(path);
            }
        }
        catch
        {
        }
#endif
    }

    private string? LoadPersistedSessionToken()
    {
#if __WASM__
        return null;
#else
        try
        {
            string path = GetSessionFilePath();
            if (System.IO.File.Exists(path))
            {
                string token = System.IO.File.ReadAllText(path).Trim();
                return string.IsNullOrWhiteSpace(token) ? null : token;
            }
        }
        catch
        {
        }
        return null;
#endif
    }

    private void SavePersistedSessionToken(string token)
    {
#if !__WASM__
        try
        {
            string path = GetSessionFilePath();
            System.IO.File.WriteAllText(path, token.Trim());
        }
        catch
        {
        }
#endif
    }

    private void ClearPersistedSessionToken()
    {
#if !__WASM__
        try
        {
            string path = GetSessionFilePath();
            if (System.IO.File.Exists(path))
            {
                System.IO.File.Delete(path);
            }
        }
        catch
        {
        }
#endif
    }

    public string ServerBaseUrl
    {
        get
        {
            string url = ResolveServerUrl();
            if (url.Contains("/hubs/playback", StringComparison.Ordinal))
            {
                return url.Substring(0, url.IndexOf("/hubs/playback", StringComparison.Ordinal));
            }
            return url;
        }
    }

    private string ResolveServerUrl()
    {
        if (!string.IsNullOrWhiteSpace(_configuredServerUrl))
        {
            return _configuredServerUrl;
        }

#if __WASM__
        string origin = WasmInterop.GetCurrentOrigin();
        if (!string.IsNullOrWhiteSpace(origin))
        {
            return $"{origin}/hubs/playback";
        }
#endif
        return "http://127.0.0.1:5000/hubs/playback";
    }

    private void EnsureConnectionBuilt()
    {
        if (_connection is not null)
        {
            return;
        }

        string effectiveUrl = ResolveServerUrl();

#if __WASM__
        WasmInterop.CleanAuthQuery();
#endif

        _connection = new HubConnectionBuilder()
            .WithUrl(effectiveUrl, options =>
            {
                if (HoldsCredential)
                {
                    options.AccessTokenProvider = () => Task.FromResult(ConnectionCredential);
                }
            })
            .AddJsonProtocol(options =>
            {
                options.PayloadSerializerOptions.TypeInfoResolver = CantusJsonContext.Default;
            })
            .WithAutomaticReconnect(
            [
                TimeSpan.Zero,
                TimeSpan.FromSeconds(1),
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(5),
                TimeSpan.FromSeconds(10)
            ])
            .Build();

        _connection.On<PlaybackStatePayload>("ReceivePlaybackState", state =>
        {
            PlaybackStateReceived?.Invoke(state);
        });

        _connection.On<LyricsPayload>("ReceiveLyrics", lyrics =>
        {
            LyricsReceived?.Invoke(lyrics);
        });

        _connection.On<TrackOffsetPayload>("ReceiveTrackOffset", offset =>
        {
            TrackOffsetReceived?.Invoke(offset);
        });

        _connection.On<List<AuthorizedSessionPayload>>("ReceiveSessions", sessions =>
        {
            SessionsReceived?.Invoke(sessions);
        });

        _connection.On<AuthorizedSessionPayload>("ReceiveAuthSession", session =>
        {
            if (session is not null && !string.IsNullOrWhiteSpace(session.Id))
            {
                bool reconnect = ShouldReconnectForAuthSession(SessionToken, session.Id);
                SavePersistedSessionToken(session.Id);
                SessionToken = session.Id;
                AuthSessionReceived?.Invoke(session);
                if (reconnect)
                {
                    _ = ReconnectWithTokenAsync(session.Id);
                }
            }
        });

        _connection.On<string>("ReceiveSessionRevoked", userId =>
        {
            ClearPersistedSessionToken();
            SessionToken = null;
            SessionRevoked?.Invoke(userId);
        });

        _connection.On<DiagnosticsPayload>("ReceiveDiagnostics", diag =>
        {
            DiagnosticsReceived?.Invoke(diag);
        });

        _connection.On<DisplayPairedPayload>("ReceiveDisplayPaired", pairing =>
        {
            if (pairing is not null && !string.IsNullOrWhiteSpace(pairing.Token))
            {
                DisplayPaired?.Invoke(pairing);
            }
        });

        _connection.On<string>("ReceiveDisplayRevoked", displayId =>
        {
            DisplayRevoked?.Invoke(displayId);
        });

        _connection.On("ReceiveCredentialRejected", () =>
        {
            CredentialRejected?.Invoke();
        });

        _connection.On("ReceiveDisplaysChanged", () =>
        {
            DisplaysChanged?.Invoke();
        });

        _connection.On<byte[]>("ReceiveVuLevels", bands =>
        {
            VuLevelsReceived?.Invoke(bands);
        });

        _connection.On<bool>("ReceiveVuLevelsDemand", hasListeners =>
        {
            VuLevelsDemandChanged?.Invoke(hasListeners);
        });

        _connection.Reconnecting += ex =>
        {
            ConnectionStateChanged?.Invoke("Reconnecting");
            return Task.CompletedTask;
        };

        _connection.Reconnected += connectionId =>
        {
            ConnectionStateChanged?.Invoke("Connected");
            TransportType = "WebSockets";
            if (RegistersForSignIn)
            {
                _ = _connection.InvokeAsync("RegisterClientLogin", ClientId);
            }
            _ = SyncClockAsync();
            Connected?.Invoke();
            return Task.CompletedTask;
        };

        _connection.Closed += ex =>
        {
            ConnectionStateChanged?.Invoke("Disconnected");
            return Task.CompletedTask;
        };
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        EnsureReconnectPollerStarted();
        await TryConnectAsync(cancellationToken);
    }

    private void EnsureReconnectPollerStarted()
    {
        _reconnectPollerTimer ??= new Timer(
            async _ => await OnReconnectPollerTickAsync(),
            null,
            ReconnectInterval,
            ReconnectInterval);
    }

    private async Task OnReconnectPollerTickAsync()
    {
        if (_isDisposed)
        {
            return;
        }

        if (State == HubConnectionState.Disconnected)
        {
            await TryConnectAsync();
        }
    }

    public async Task<bool> TryConnectAsync(CancellationToken cancellationToken = default)
    {
        if (_isDisposed)
        {
            return false;
        }

        if (!await _connectionLock.WaitAsync(0, cancellationToken))
        {
            return false;
        }

        try
        {
            if (_connection is not null && _connection.State == HubConnectionState.Connected)
            {
                return true;
            }

            EnsureConnectionBuilt();

            if (_connection is null || _connection.State != HubConnectionState.Disconnected)
            {
                return _connection?.State == HubConnectionState.Connected;
            }

            ConnectionStateChanged?.Invoke("Connecting");
            await _connection.StartAsync(cancellationToken);
            ConnectionStateChanged?.Invoke("Connected");
            TransportType = "WebSockets";

            if (RegistersForSignIn)
            {
                _ = _connection.InvokeAsync("RegisterClientLogin", ClientId, cancellationToken);
            }

            _clockSyncTimer ??= new Timer(async _ => await SyncClockAsync(), null, 0, 5000);
            _ = SyncClockAsync();
            Connected?.Invoke();
            return true;
        }
        catch (Exception)
        {
            ConnectionStateChanged?.Invoke("Disconnected");
            return false;
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    public async Task SyncClockAsync()
    {
        if (_connection is null || _connection.State != HubConnectionState.Connected)
        {
            return;
        }

        try
        {
            long t1 = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            ClockSyncResponsePayload response = await _connection
                .InvokeAsync<ClockSyncResponsePayload>("SyncClock", t1);
            long t4 = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            _clockOffset.AddSample(t1, response.ServerReceiveTimeMs, response.ServerSendTimeMs, t4);
        }
        catch
        {
            // Transient clock sync error ignored
        }
    }

    public void ProcessNtpSample(long rawRtt, long rawOffset, long timestampMs)
        => _clockOffset.AddSample(rawRtt, rawOffset, timestampMs);

    public async Task SetTrackOffsetAsync(string trackId, int offsetMs)
    {
        if (_connection is not null && _connection.State == HubConnectionState.Connected)
        {
            await _connection.InvokeAsync("SetTrackOffset", trackId, offsetMs);
        }
    }

    public Task<PlayerCommandResult> SendPlayerCommandAsync(string command)
        => InvokePlayerActionAsync("SendPlayerCommand", command);

    public Task<PlayerCommandResult> SetPlayerVolumeAsync(int volumePercent)
        => InvokePlayerActionAsync("SetPlayerVolume", volumePercent);

    public Task<PlayerCommandResult> SeekPlaybackAsync(long positionMs)
        => InvokePlayerActionAsync("SeekPlayback", positionMs);

    public Task<PlayerCommandResult> SetShuffleAsync(bool enabled)
        => InvokePlayerActionAsync("SetShuffle", enabled);

    public Task<PlayerCommandResult> SetRepeatAsync(string repeatMode)
        => InvokePlayerActionAsync("SetRepeat", repeatMode);

    private async Task<PlayerCommandResult> InvokePlayerActionAsync(string hubMethod, object argument)
    {
        if (_connection is null || _connection.State != HubConnectionState.Connected)
        {
            _logger.LogWarning(
                "Player action {HubMethod} not sent: hub connection state is {State}",
                hubMethod,
                _connection?.State.ToString() ?? "not created");
            return PlayerCommandResult.Failed;
        }

        try
        {
            // The hub returns the result as an int: the trimmed WASM build
            // cannot deserialize enum return values from SignalR.
            object? raw = await _connection.InvokeCoreAsync(hubMethod, typeof(int), new[] { argument });
            int result = raw is int i ? i : (int)PlayerCommandResult.Failed;
            if (result < (int)PlayerCommandResult.Success || result > (int)PlayerCommandResult.Failed)
            {
                _logger.LogWarning(
                    "Player action {HubMethod} returned unrecognised result {Result}",
                    hubMethod,
                    result);
                return PlayerCommandResult.Failed;
            }

            return (PlayerCommandResult)result;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Player action {HubMethod} failed before the server answered", hubMethod);
            return PlayerCommandResult.Failed;
        }
    }

    public async Task<int> PublishLocalPlaybackAsync(LocalPlaybackUpdatePayload update)
    {
        HubConnection? connection = _connection;
        if (connection is null || connection.State != HubConnectionState.Connected)
        {
            return (int)LocalPublishResult.NotConnected;
        }

        try
        {
            object? raw = await connection.InvokeCoreAsync("PublishLocalPlayback", typeof(int), new object[] { update });
            return raw is int result && result >= (int)LocalPublishResult.Accepted && result <= (int)LocalPublishResult.Invalid
                ? result
                : (int)LocalPublishResult.Invalid;
        }
        catch (HubException)
        {
            // The server failed the call: a transient fault, or a server without local playback.
            return (int)LocalPublishResult.ServerError;
        }
        catch
        {
            return (int)LocalPublishResult.NotConnected;
        }
    }

    public async Task SubscribeToUserAsync(string? userId)
    {
        if (_connection is not null && _connection.State == HubConnectionState.Connected)
        {
            await _connection.InvokeAsync("SubscribeToUser", userId);
        }
    }

    public async Task ReportVisibilityAsync(bool isVisible)
    {
        if (_connection is not null && _connection.State == HubConnectionState.Connected)
        {
            try
            {
                await _connection.InvokeAsync("ReportClientVisibility", isVisible);
            }
            catch
            {
            }
        }
    }

    public async Task RefreshPlaybackAsync()
    {
        if (_connection is not null && _connection.State == HubConnectionState.Connected)
        {
            try
            {
                await _connection.InvokeAsync("RefreshPlayback");
            }
            catch
            {
            }
        }
    }

    public async Task SetVuMeterListeningAsync(bool isListening)
    {
        HubConnection? connection = _connection;
        if (connection is null || connection.State != HubConnectionState.Connected)
        {
            return;
        }

        try
        {
            await connection.InvokeAsync("SetVuMeterListening", isListening);
        }
        catch
        {
        }
    }

    public async Task PublishVuLevelsAsync(byte[] bands)
    {
        HubConnection? connection = _connection;
        if (connection is null || connection.State != HubConnectionState.Connected)
        {
            return;
        }

        try
        {
            await connection.SendAsync("PublishVuLevels", bands);
        }
        catch
        {
        }
    }

    public async Task LogoutAsync()
    {
        try
        {
            string url = ResolveServerUrl();
            string baseUrl = url.Contains("/hubs/playback", StringComparison.Ordinal)
                ? url.Substring(0, url.IndexOf("/hubs/playback", StringComparison.Ordinal))
                : url;

            using System.Net.Http.HttpClient http = new();
            if (!string.IsNullOrWhiteSpace(SessionToken))
            {
                http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", SessionToken);
            }
            await http.PostAsync($"{baseUrl}/api/auth/logout", null);
        }
        catch
        {
        }

        ClearPersistedSessionToken();
        SessionToken = null;
        await _connectionLock.WaitAsync();
        try
        {
            if (_connection is not null)
            {
                await _connection.StopAsync();
                await _connection.DisposeAsync();
                _connection = null;
            }
        }
        finally
        {
            _connectionLock.Release();
        }
        await TryConnectAsync();
    }

    public async Task ReconnectWithTokenAsync(string? sessionToken)
    {
        SessionToken = sessionToken;
        if (!string.IsNullOrWhiteSpace(sessionToken))
        {
            SavePersistedSessionToken(sessionToken);
        }
        else
        {
            ClearPersistedSessionToken();
        }

        await _connectionLock.WaitAsync();
        try
        {
            if (_connection is not null)
            {
                await _connection.StopAsync();
                await _connection.DisposeAsync();
                _connection = null;
            }
        }
        finally
        {
            _connectionLock.Release();
        }
        await TryConnectAsync();
    }

    public async Task ReconnectWithDisplayTokenAsync(string? displayToken)
    {
        DisplayToken = string.IsNullOrWhiteSpace(displayToken) ? null : displayToken;

        // Pairing is offered only after the server returned no Sessions, so a Session token
        // still held here is stale. Kept, it would win the credential order and hide the
        // Display token from the server on every connection.
        if (DisplayToken is not null && !string.IsNullOrWhiteSpace(SessionToken))
        {
            ClearPersistedSessionToken();
            SessionToken = null;
        }

        await _connectionLock.WaitAsync();
        try
        {
            if (_connection is not null)
            {
                await _connection.StopAsync();
                await _connection.DisposeAsync();
                _connection = null;
            }
        }
        finally
        {
            _connectionLock.Release();
        }
        await TryConnectAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _isDisposed = true;
        if (_reconnectPollerTimer is not null)
        {
            await _reconnectPollerTimer.DisposeAsync();
        }
        if (_clockSyncTimer is not null)
        {
            await _clockSyncTimer.DisposeAsync();
        }
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
        _connectionLock.Dispose();
    }
}
