using Cantus.Client.Services;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.Services;

public sealed class ClockSkewTextTests
{
    [Theory]
    [InlineData(0, "+0ms")]
    [InlineData(42, "+42ms")]
    [InlineData(-999, "-999ms")]
    [InlineData(1_000, "+1.0s")]
    [InlineData(-12_345, "-12.3s")]
    [InlineData(59_960, "+59.9s")]
    [InlineData(60_000, "+1m")]
    [InlineData(-3_600_000, "-1h")]
    [InlineData(-10_799_050, "-2h 59m 59s")]
    [InlineData(90_061_000, "+25h 1m 1s")]
    public void Format_PicksAUnitThatReadsAtAGlance(long skewMs, string expected)
    {
        ClockSkewText.Format(skewMs).Should().Be(expected);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(4_999, false)]
    [InlineData(-4_999, false)]
    [InlineData(5_000, true)]
    [InlineData(-10_799_050, true)]
    public void IsLarge_FlagsOffsetsThatAutomaticTimeSyncWouldNotLeave(long skewMs, bool expected)
    {
        ClockSkewText.IsLarge(skewMs).Should().Be(expected);
    }

    [Fact]
    public void GetWarning_ForASmallOffset_IsEmpty()
    {
        ClockSkewText.GetWarning(-427).Should().BeEmpty();
    }

    [Fact]
    public void GetWarning_ForAServerBehind_SaysHowFarAndWhatToCheck()
    {
        string warning = ClockSkewText.GetWarning(-10_799_050);

        warning.Should().StartWith("The server's clock is 2h 59m 59s behind this device's.");
        warning.Should().Contain("automatic time and the right time zone");
    }

    [Fact]
    public void GetWarning_ForAServerAhead_SaysAheadOf()
    {
        ClockSkewText.GetWarning(7_500).Should().StartWith("The server's clock is 7.5s ahead of this device's.");
    }
}
