using Xunit;

namespace Cantus.Client.Tests.Services;

/// <summary>
/// Tests that reset process-wide client state. They run alone, after the parallel tests,
/// because code under test elsewhere logs through ClientLoggingManager and initializes it.
/// </summary>
[CollectionDefinition(NAME, DisableParallelization = true)]
public sealed class StaticClientStateCollection
{
    public const string NAME = "Static client state";
}
