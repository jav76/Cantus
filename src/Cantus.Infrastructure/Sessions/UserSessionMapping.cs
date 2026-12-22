using Cantus.Core.Models;
using Cantus.Infrastructure.Persistence.Entities;

namespace Cantus.Infrastructure.Sessions;

internal static class UserSessionMapping
{
    /// <summary>Maps a stored Session without its tokens, which stay encrypted in the row.</summary>
    public static UserSession ToModel(this UserSessionEntity entity)
    {
        return new UserSession
        {
            Id = entity.Id,
            Kind = entity.Kind,
            SpotifyUserId = entity.SpotifyUserId,
            DisplayName = entity.DisplayName,
            Email = entity.Email,
            ProfileImageUrl = entity.ProfileImageUrl,
            ExpiresAtUtc = entity.ExpiresAtUtc,
            CreatedAtUtc = entity.CreatedAtUtc,
            UpdatedAtUtc = entity.UpdatedAtUtc
        };
    }
}
