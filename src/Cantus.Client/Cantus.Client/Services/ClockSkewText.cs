using System;
using System.Collections.Generic;

namespace Cantus.Client.Services;

/// <summary>
/// Describes the measured offset between the server's clock and this device's. Cantus corrects
/// for any offset, but one this large means a clock or time zone is set wrong on one of them.
/// </summary>
public static class ClockSkewText
{
    /// <summary>Clocks kept by automatic time sync agree to well under a second.</summary>
    public static readonly TimeSpan WARNING_THRESHOLD = TimeSpan.FromSeconds(5);

    public static bool IsLarge(long skewMs) => Math.Abs(skewMs) >= WARNING_THRESHOLD.TotalMilliseconds;

    /// <summary>Milliseconds under a second, seconds under a minute, then hours, minutes and seconds.</summary>
    public static string Format(long skewMs)
    {
        string sign = skewMs < 0 ? "-" : "+";
        TimeSpan magnitude = TimeSpan.FromMilliseconds(Math.Abs(skewMs));

        if (magnitude < TimeSpan.FromSeconds(1))
        {
            return $"{sign}{magnitude.TotalMilliseconds:0}ms";
        }

        if (magnitude < TimeSpan.FromMinutes(1))
        {
            // Truncated, so 59.96 s does not read as 60.0s.
            return $"{sign}{Math.Floor(magnitude.TotalSeconds * 10) / 10:0.0}s";
        }

        List<string> parts = new();
        long hours = (long)magnitude.TotalHours;
        if (hours > 0)
        {
            parts.Add($"{hours}h");
        }

        if (magnitude.Minutes > 0)
        {
            parts.Add($"{magnitude.Minutes}m");
        }

        if (magnitude.Seconds > 0)
        {
            parts.Add($"{magnitude.Seconds}s");
        }

        return sign + string.Join(" ", parts);
    }

    /// <summary>Empty unless the offset is large enough to point at a clock set wrong.</summary>
    public static string GetWarning(long skewMs)
    {
        if (!IsLarge(skewMs))
        {
            return string.Empty;
        }

        string direction = skewMs < 0 ? "behind" : "ahead of";

        return $"The server's clock is {Format(skewMs).TrimStart('+', '-')} {direction} this device's. "
            + "Cantus corrects for it, but check that both use automatic time and the right time zone.";
    }
}
