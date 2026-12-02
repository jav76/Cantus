using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Cantus.Server.Services;

public static class ForwardedHeadersServiceCollectionExtensions
{
    /// <summary>
    /// Forwarded headers are only honoured from proxies the operator trusts.
    /// Trusting every remote address (the previous KnownProxies/KnownIPNetworks
    /// clear) lets any client spoof X-Forwarded-For and X-Forwarded-Proto, which
    /// feed host URL resolution and request logging. The ASP.NET default trusts
    /// loopback only; proxies elsewhere (containers, another host) are opted in
    /// by address or network, or wholesale via TrustAllProxies when the server
    /// is not directly reachable by clients.
    /// </summary>
    public static IServiceCollection AddTrustedForwardedHeaders(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        bool trustAllProxies = configuration.GetValue<bool>("ForwardedHeaders:TrustAllProxies");
        string[] knownProxies = configuration
            .GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? Array.Empty<string>();
        string[] knownNetworks = configuration
            .GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? Array.Empty<string>();

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.All;

            if (trustAllProxies)
            {
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
                return;
            }

            AddKnownProxies(options, knownProxies);
            AddKnownNetworks(options, knownNetworks);
        });

        return services;
    }

    private static void AddKnownProxies(ForwardedHeadersOptions options, string[] knownProxies)
    {
        foreach (string proxy in knownProxies)
        {
            if (IPAddress.TryParse(proxy, out IPAddress? address))
            {
                options.KnownProxies.Add(address);
            }
        }
    }

    private static void AddKnownNetworks(ForwardedHeadersOptions options, string[] knownNetworks)
    {
        foreach (string network in knownNetworks)
        {
            if (System.Net.IPNetwork.TryParse(network, out System.Net.IPNetwork parsedNetwork))
            {
                options.KnownIPNetworks.Add(parsedNetwork);
            }
        }
    }
}
