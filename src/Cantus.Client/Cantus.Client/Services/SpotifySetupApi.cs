using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Cantus.Client.Services;

public sealed class SpotifySetupApi : ISpotifySetupApi
{
    public const string SETUP_PATH = "/api/auth/spotify/setup";

    private readonly ISignalRPlaybackClient _connection;
    private readonly HttpClient _httpClient;

    public SpotifySetupApi(ISignalRPlaybackClient connection, HttpClient httpClient)
    {
        _connection = connection;
        _httpClient = httpClient;
    }

    public async Task<SpotifySetupInfoPayload?> GetSetupInfoAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            string baseUrl = _connection.ServerBaseUrl.TrimEnd('/');
            using HttpResponseMessage response = await _httpClient.GetAsync($"{baseUrl}{SETUP_PATH}", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            return JsonSerializer.Deserialize(body, CantusJsonContext.Default.SpotifySetupInfoPayload);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
