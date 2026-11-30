using System;
using System.Threading;
using System.Threading.Tasks;
using Cantus.Client.Services;
using FluentAssertions;
using Moq;
using Xunit;

namespace Cantus.Client.Tests.Services;

public sealed class RemoteAudioLevelSourceTests
{
    private readonly Mock<ISignalRPlaybackClient> _client = new();

    [Fact]
    public async Task StartAsync_RegistersAsAListenerAndStarts()
    {
        using RemoteAudioLevelSource source = new(_client.Object);

        AudioLevelSourceStartResult result = await source.StartAsync(isUserInitiated: false, CancellationToken.None);

        result.Should().Be(AudioLevelSourceStartResult.Started);
        source.IsActive.Should().BeTrue();
        _client.Verify(c => c.SetVuMeterListeningAsync(true), Times.Once);
    }

    [Fact]
    public async Task TryReadBands_ReturnsEachFrameOnceScaledToOne()
    {
        using RemoteAudioLevelSource source = await StartedAsync();
        float[] bands = new float[3];

        source.TryReadBands(bands).Should().BeFalse("nothing has arrived yet");
        _client.Raise(c => c.VuLevelsReceived += null, new byte[] { 0, 51, 255 });

        source.TryReadBands(bands).Should().BeTrue();
        bands.Should().Equal(0f, 0.2f, 1f);
        source.TryReadBands(bands).Should().BeFalse("the frame was already read");
    }

    [Fact]
    public async Task TryReadBands_KeepsOnlyTheNewestFrame()
    {
        using RemoteAudioLevelSource source = await StartedAsync();
        float[] bands = new float[1];

        _client.Raise(c => c.VuLevelsReceived += null, new byte[] { 10 });
        _client.Raise(c => c.VuLevelsReceived += null, new byte[] { 255 });

        source.TryReadBands(bands).Should().BeTrue();
        bands[0].Should().Be(1f);
        source.TryReadBands(bands).Should().BeFalse();
    }

    [Fact]
    public async Task TryReadBands_FrameOfAnotherBandCount_IsStretchedToFit()
    {
        using RemoteAudioLevelSource source = await StartedAsync();
        float[] bands = new float[4];

        _client.Raise(c => c.VuLevelsReceived += null, new byte[] { 0, 255 });

        source.TryReadBands(bands).Should().BeTrue();
        bands.Should().Equal(0f, 0f, 1f, 1f);
    }

    [Fact]
    public async Task Reconnect_RegistersAgain()
    {
        using RemoteAudioLevelSource source = await StartedAsync();

        _client.Raise(c => c.Connected += null);

        _client.Verify(c => c.SetVuMeterListeningAsync(true), Times.Exactly(2));
    }

    [Fact]
    public async Task Dispose_StopsListeningAndIgnoresLaterFrames()
    {
        RemoteAudioLevelSource source = await StartedAsync();

        source.Dispose();
        _client.Raise(c => c.VuLevelsReceived += null, new byte[] { 255 });
        _client.Raise(c => c.Connected += null);

        source.IsActive.Should().BeFalse();
        source.TryReadBands(new float[1]).Should().BeFalse();
        _client.Verify(c => c.SetVuMeterListeningAsync(false), Times.Once);
        _client.Verify(c => c.SetVuMeterListeningAsync(true), Times.Once);
    }

    [Fact]
    public void Dispose_BeforeStart_DoesNotTouchTheServer()
    {
        RemoteAudioLevelSource source = new(_client.Object);

        source.Dispose();

        _client.Verify(c => c.SetVuMeterListeningAsync(It.IsAny<bool>()), Times.Never);
    }

    private async Task<RemoteAudioLevelSource> StartedAsync()
    {
        _client.Setup(c => c.SetVuMeterListeningAsync(It.IsAny<bool>())).Returns(Task.CompletedTask);
        RemoteAudioLevelSource source = new(_client.Object);
        await source.StartAsync(isUserInitiated: false, CancellationToken.None);
        return source;
    }
}
