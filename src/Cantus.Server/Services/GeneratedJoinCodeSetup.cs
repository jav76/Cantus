using Cantus.Infrastructure.Sessions;
using Microsoft.Extensions.Options;

namespace Cantus.Server.Services;

/// <summary>Fills in the generated join code when Local Sessions need one and the operator set none.</summary>
public sealed class GeneratedJoinCodeSetup : IPostConfigureOptions<LocalSessionOptions>
{
    private readonly GeneratedJoinCode _generatedJoinCode;

    public GeneratedJoinCodeSetup(GeneratedJoinCode generatedJoinCode)
    {
        _generatedJoinCode = generatedJoinCode;
    }

    public void PostConfigure(string? name, LocalSessionOptions options)
    {
        if (options.Enabled && !options.RequiresJoinCode && !options.AllowWithoutJoinCode)
        {
            options.JoinCode = _generatedJoinCode.Value;
        }
    }
}
