using Cantus.Server.Services;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Cantus.Server.Tests.Services;

public sealed class VuLevelRelayTests
{
    private const string OWNER = "owner-1";
    private const string OTHER_OWNER = "owner-2";

    private readonly FakeTimeProvider _time = new();
    private readonly VuLevelRelay _relay;

    public VuLevelRelayTests()
    {
        _relay = new VuLevelRelay(_time);
    }

    [Fact]
    public void SetListening_ReportsOnlyTheFirstListenerAndTheLastToLeave()
    {
        _relay.SetListening("tv", OWNER, true).Should().BeTrue();
        _relay.SetListening("web", OWNER, true).Should().BeFalse();
        _relay.SetListening("tv", OWNER, false).Should().BeFalse();
        _relay.HasListeners(OWNER).Should().BeTrue();

        _relay.SetListening("web", OWNER, false).Should().BeTrue();
        _relay.HasListeners(OWNER).Should().BeFalse();
    }

    [Fact]
    public void SetListening_Repeated_DoesNotReportAChange()
    {
        _relay.SetListening("tv", OWNER, true);

        _relay.SetListening("tv", OWNER, true).Should().BeFalse();
        _relay.GetListeners(OWNER, "desktop").Should().Equal("tv");
    }

    [Fact]
    public void GetListeners_LeavesOutTheExcludedConnectionAndOtherOwners()
    {
        _relay.SetListening("tv", OWNER, true);
        _relay.SetListening("desktop", OWNER, true);
        _relay.SetListening("stranger", OTHER_OWNER, true);

        _relay.GetListeners(OWNER, "desktop").Should().Equal("tv");
        _relay.GetListeners("nobody", "desktop").Should().BeEmpty();
    }

    [Fact]
    public void RemoveConnection_OfTheLastListener_ReportsItsOwner()
    {
        _relay.SetListening("tv", OWNER, true);

        _relay.RemoveConnection("tv", out string? ownerId).Should().BeTrue();

        ownerId.Should().Be(OWNER);
        _relay.HasListeners(OWNER).Should().BeFalse();
    }

    [Fact]
    public void RemoveConnection_OfANonListener_ReportsNothing()
    {
        _relay.RemoveConnection("desktop", out string? ownerId).Should().BeFalse();

        ownerId.Should().BeNull();
    }

    [Fact]
    public void TryAcceptFrame_SecondPublisher_IsRefusedWhileTheFirstKeepsSending()
    {
        _relay.TryAcceptFrame("desktop", OWNER).Should().BeTrue();
        _time.Advance(TimeSpan.FromMilliseconds(VuLevelRelay.PUBLISHER_HANDOVER_MS - 1));

        _relay.TryAcceptFrame("laptop", OWNER).Should().BeFalse();
    }

    [Fact]
    public void TryAcceptFrame_SecondPublisher_TakesOverOnceTheFirstGoesQuiet()
    {
        _relay.TryAcceptFrame("desktop", OWNER).Should().BeTrue();
        _time.Advance(TimeSpan.FromMilliseconds(VuLevelRelay.PUBLISHER_HANDOVER_MS));

        _relay.TryAcceptFrame("laptop", OWNER).Should().BeTrue();
        _relay.TryAcceptFrame("desktop", OWNER).Should().BeFalse();
    }

    [Fact]
    public void TryAcceptFrame_AfterThePublisherDisconnects_AcceptsAnotherAtOnce()
    {
        _relay.TryAcceptFrame("desktop", OWNER).Should().BeTrue();

        _relay.RemoveConnection("desktop", out _);

        _relay.TryAcceptFrame("laptop", OWNER).Should().BeTrue();
    }

    [Fact]
    public void TryAcceptFrame_Burst_IsCappedAndRefillsAtTheFrameRate()
    {
        int accepted = 0;
        for (int i = 0; i < VuLevelRelay.BURST_FRAMES * 3; i++)
        {
            if (_relay.TryAcceptFrame("desktop", OWNER))
            {
                accepted++;
            }
        }

        accepted.Should().Be(VuLevelRelay.BURST_FRAMES);

        _time.Advance(TimeSpan.FromMilliseconds(Math.Ceiling(1000.0 / VuLevelRelay.MAX_FRAMES_PER_SECOND)));
        _relay.TryAcceptFrame("desktop", OWNER).Should().BeTrue();
        _relay.TryAcceptFrame("desktop", OWNER).Should().BeFalse();
    }

    [Fact]
    public void TryAcceptFrame_SteadyStreamAtTheLimit_IsNeverRefused()
    {
        TimeSpan interval = TimeSpan.FromMilliseconds(1000.0 / VuLevelRelay.MAX_FRAMES_PER_SECOND);
        for (int i = 0; i < VuLevelRelay.MAX_FRAMES_PER_SECOND * 5; i++)
        {
            _relay.TryAcceptFrame("desktop", OWNER).Should().BeTrue();
            _time.Advance(interval);
        }
    }
}
