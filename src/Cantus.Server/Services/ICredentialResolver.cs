using Cantus.Core.Models;
using Microsoft.AspNetCore.Http;

namespace Cantus.Server.Services;

public enum CredentialKind
{
    Session,
    Display
}

/// <summary>
/// Who is calling and what their credential allows. <see cref="Owner"/> is the Session the
/// caller acts for: the caller's own Session, or the Session a Display is paired to.
/// </summary>
public sealed record CallerCredential(CredentialKind Kind, UserSession Owner, DisplayInfo? Display)
{
    public bool IsSession => Kind == CredentialKind.Session;
}

public interface ICredentialResolver
{
    /// <summary>
    /// Resolves the request's credential to a caller. A valid Session wins over a Display
    /// token when both are present. Returns null for anonymous or unknown credentials, and
    /// throws when a lookup fails, so a null result for a request that
    /// <see cref="PresentsCredential"/> means the credential matches no Session or Display.
    /// </summary>
    Task<CallerCredential?> ResolveAsync(HttpContext? httpContext, CancellationToken cancellationToken = default);

    /// <summary>Whether the request carries any credential in a slot <see cref="ResolveAsync"/> reads.</summary>
    bool PresentsCredential(HttpContext? httpContext);
}
