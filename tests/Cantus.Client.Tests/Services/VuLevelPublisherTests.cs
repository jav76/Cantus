using System.Threading.Tasks;
using Cantus.Client.Services;
using FluentAssertions;
using Moq;
using Xunit;

namespace Cantus.Client.Tests.Services;

public sealed class VuLevelPublisherTests
{
    private const long INTERVAL = VuLevelPublisher.MIN_INTERVAL_MS;

    private readonly Mock<ISignalRPlaybackClient> _client = new();
    private readonly VuLevelPublisher _publisher;

    public VuLevelPublisherTests()
    {
        _client.Setup(c => c.PublishVuLevelsAsync(It.IsAny<byte[]>())).Returns(Task.CompletedTask);
        _publisher = new VuLevelPublisher(_client.Object);
    }

    [Fact]
    public void Offer_WithoutListeners_SendsNothing()
    {
        _publisher.Offer(new float[] { 0.5f }, 1_000);

        _client.Verify(c => c.PublishVuLevelsAsync(It.IsAny<byte[]>()), Times.Never);
    }

    [Fact]
    public void Offer_WithListeners_SendsTheBandsAsBytes()
    {
        _client.Raise(c => c.VuLevelsDemandChanged += null, true);

        _publisher.Offer(new float[] { 0f, 0.2f, 1f, 1.5f, -0.3f }, 1_000);

        _client.Verify(c => c.PublishVuLevelsAsync(It.Is<byte[]>(b =>
            b.Length == 5 && b[0] == 0 && b[1] == 51 && b[2] == 255 && b[3] == 255 && b[4] == 0)), Times.Once);
    }

    [Fact]
    public void Offer_FasterThanTheInterval_IsThrottled()
    {
        _client.Raise(c => c.VuLevelsDemandChanged += null, true);

        _publisher.Offer(new float[] { 0.5f }, 1_000);
        _publisher.Offer(new float[] { 0.5f }, 1_000 + INTERVAL - 1);
        _publisher.Offer(new float[] { 0.5f }, 1_000 + INTERVAL);

        _client.Verify(c => c.PublishVuLevelsAsync(It.IsAny<byte[]>()), Times.Exactly(2));
    }

    [Fact]
    public void Offer_AfterTheLastListenerLeaves_Stops()
    {
        _client.Raise(c => c.VuLevelsDemandChanged += null, true);
        _client.Raise(c => c.VuLevelsDemandChanged += null, false);

        _publisher.Offer(new float[] { 0.5f }, 1_000);

        _client.Verify(c => c.PublishVuLevelsAsync(It.IsAny<byte[]>()), Times.Never);
    }

    [Theory]
    [InlineData("Reconnecting")]
    [InlineData("Disconnected")]
    public void ConnectionLost_ForgetsTheListeners(string state)
    {
        _client.Raise(c => c.VuLevelsDemandChanged += null, true);

        _client.Raise(c => c.ConnectionStateChanged += null, state);

        _publisher.HasListeners.Should().BeFalse("the next connection is told the demand again");
    }

    [Fact]
    public void Dispose_StopsFollowingTheDemand()
    {
        _publisher.Dispose();

        _client.Raise(c => c.VuLevelsDemandChanged += null, true);

        _publisher.HasListeners.Should().BeFalse();
    }
}
