using Xunit;

namespace Cantus.Infrastructure.Tests.Sessions;

/// <summary>
/// <see cref="Cantus.Infrastructure.Sessions.SessionService"/> caches Sessions in a static
/// dictionary, so test classes that create one must not run in parallel.
/// </summary>
[CollectionDefinition(NAME)]
public sealed class SessionCacheCollection
{
    public const string NAME = "SessionService session cache";
}
