using Cantus.Core.Logging;
using Cantus.Infrastructure.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cantus.Server.Services;

public static class ServerLoggingBuilderExtensions
{
    /// <summary>
    /// Replaces the default providers with log4net and sets the minimum level and category
    /// filters for the chosen logging configuration.
    /// </summary>
    public static ILoggingBuilder AddCantusServerLogging(
        this ILoggingBuilder logging,
        LoggingConfiguration loggingConfig)
    {
        LogLevel minLogLevel = loggingConfig switch
        {
            LoggingConfiguration.None => LogLevel.Information,
            LoggingConfiguration.Debug => LogLevel.Debug,
            LoggingConfiguration.Trace => LogLevel.Trace,
            _ => LogLevel.Information
        };

        logging.ClearProviders();
        logging.SetMinimumLevel(minLogLevel);
        logging.Services.Configure<LoggerFilterOptions>(options =>
        {
            options.MinLevel = minLogLevel;
            options.Rules.Clear();
            if (loggingConfig is LoggingConfiguration.None)
            {
                options.Rules.Add(new LoggerFilterRule(null, null, LogLevel.Information, null));
                options.Rules.Add(new LoggerFilterRule(null, "Microsoft", LogLevel.Warning, null));
                options.Rules.Add(new LoggerFilterRule(null, "System", LogLevel.Warning, null));
            }
            else if (loggingConfig is LoggingConfiguration.Debug)
            {
                options.Rules.Add(new LoggerFilterRule(null, null, LogLevel.Debug, null));
                options.Rules.Add(new LoggerFilterRule(null, "Microsoft", LogLevel.Information, null));
                options.Rules.Add(new LoggerFilterRule(null, "System", LogLevel.Information, null));
            }
            else if (loggingConfig is LoggingConfiguration.Trace)
            {
                options.Rules.Add(new LoggerFilterRule(null, null, LogLevel.Trace, null));
            }
        });
        logging.AddProvider(new Log4NetLoggerProvider());

        return logging;
    }
}
