using Cantus.Core.Interfaces;
using Cantus.Core.Models;
using Cantus.Infrastructure.Persistence.Entities;
using Cantus.Infrastructure.Sessions;
using Cantus.Server.Hubs;
using Cantus.Server.Tests.TestSupport;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Cantus.Server.Tests.Hubs;

/// <summary>
/// VU meter levels relayed over real SignalR connections: a capturing Session connection
/// learns when someone listens, and its frames reach the owner's other listeners, Displays
/// included, but never the publisher itself or a connection that is not listening.
/// </summary>
public sealed class PlaybackHubVuLevelsTests : IClassFixture<WebApplicationFactory<Program>>, IAsyncLifetime
{
    private const string LISTEN = nameof(PlaybackHub.SetVuMeterListening);
    private const string PUBLISH = nameof(PlaybackHub.PublishVuLevels);
    private const string LEVELS = nameof(IPlaybackClient.ReceiveVuLevels);
    private const string DEMAND = nameof(IPlaybackClient.ReceiveVuLevelsDemand);
    private static readonly TimeSpan QUIET_PERIOD = TimeSpan.FromMilliseconds(300);

    private readonly DisplayTestHost _host;

    public PlaybackHubVuLevelsTests(WebApplicationFactory<Program> factory)
    {
        _host = new DisplayTestHost(
            factory,
            configureServices: services => services.AddScoped(_ => Mock.Of<ILyricsProvider>()));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _host.DisposeAsync().AsTask();

    [Fact]
    public async Task DisplayListening_TellsTheOwnerAndReceivesTheOwnersFrames()
    {
        UserSessionEntity owner = await _host.Store.SeedSessionAsync("Owner");
        CreatedDisplay tv = await _host.Store.CreateDisplayService().CreateAsync(owner.Id, "TV");
        HubConnection desktop = await _host.ConnectAsync(owner.Id);
        HubConnection display = await _host.ConnectDisplayAsync(tv);
        Task<bool> demand = NextAsync<bool>(desktop, DEMAND);

        await display.InvokeAsync(LISTEN, true);

        (await DisplayTestHost.WaitAsync(demand)).Should().BeTrue();

        Task<byte[]> frame = NextAsync<byte[]>(display, LEVELS);
        byte[] bands = Enumerable.Range(0, 48).Select(i => (byte)(i * 5)).ToArray();
        await desktop.InvokeAsync(PUBLISH, bands);

        (await DisplayTestHost.WaitAsync(frame)).Should().Equal(bands);
    }

    [Fact]
    public async Task Publish_NeverEchoesToThePublisherOrANonListener()
    {
        UserSessionEntity owner = await _host.Store.SeedSessionAsync("Owner");
        HubConnection desktop = await _host.ConnectAsync(owner.Id);
        HubConnection browser = await _host.ConnectAsync(owner.Id);
        HubConnection idle = await _host.ConnectAsync(owner.Id);
        int echoes = 0;
        int idleFrames = 0;
        desktop.On<byte[]>(LEVELS, _ => Interlocked.Increment(ref echoes));
        idle.On<byte[]>(LEVELS, _ => Interlocked.Increment(ref idleFrames));
        await desktop.InvokeAsync(LISTEN, true);
        await browser.InvokeAsync(LISTEN, true);
        Task<byte[]> frame = NextAsync<byte[]>(browser, LEVELS);

        await desktop.InvokeAsync(PUBLISH, new byte[] { 1, 2, 3 });

        (await DisplayTestHost.WaitAsync(frame)).Should().Equal(1, 2, 3);
        await Task.Delay(QUIET_PERIOD);
        echoes.Should().Be(0);
        idleFrames.Should().Be(0);
    }

    [Fact]
    public async Task Publish_FromADisplay_IsDropped()
    {
        UserSessionEntity owner = await _host.Store.SeedSessionAsync("Owner");
        CreatedDisplay tv = await _host.Store.CreateDisplayService().CreateAsync(owner.Id, "TV");
        HubConnection browser = await _host.ConnectAsync(owner.Id);
        HubConnection display = await _host.ConnectDisplayAsync(tv);
        int frames = 0;
        browser.On<byte[]>(LEVELS, _ => Interlocked.Increment(ref frames));
        await browser.InvokeAsync(LISTEN, true);

        await display.InvokeAsync(PUBLISH, new byte[] { 9, 9, 9 });

        await Task.Delay(QUIET_PERIOD);
        frames.Should().Be(0, "a Display is view-only and must not feed the owner's meters");
    }

    [Fact]
    public async Task Publish_OfAnOversizedFrame_IsDropped()
    {
        UserSessionEntity owner = await _host.Store.SeedSessionAsync("Owner");
        HubConnection desktop = await _host.ConnectAsync(owner.Id);
        HubConnection browser = await _host.ConnectAsync(owner.Id);
        int frames = 0;
        browser.On<byte[]>(LEVELS, _ => Interlocked.Increment(ref frames));
        await browser.InvokeAsync(LISTEN, true);

        await desktop.InvokeAsync(PUBLISH, new byte[1024]);

        await Task.Delay(QUIET_PERIOD);
        frames.Should().Be(0);
    }

    [Fact]
    public async Task LastListenerDisconnecting_TellsTheOwnerToStop()
    {
        UserSessionEntity owner = await _host.Store.SeedSessionAsync("Owner");
        HubConnection desktop = await _host.ConnectAsync(owner.Id);
        HubConnection browser = await _host.ConnectAsync(owner.Id);
        Task<bool> started = NextAsync<bool>(desktop, DEMAND, hasListeners => hasListeners);
        await browser.InvokeAsync(LISTEN, true);
        await DisplayTestHost.WaitAsync(started);
        Task<bool> stopped = NextAsync<bool>(desktop, DEMAND, hasListeners => !hasListeners);

        await browser.StopAsync();

        (await DisplayTestHost.WaitAsync(stopped)).Should().BeFalse();
    }

    [Fact]
    public async Task SessionConnecting_WhileSomeoneListens_IsToldAtOnce()
    {
        UserSessionEntity owner = await _host.Store.SeedSessionAsync("Owner");
        HubConnection browser = await _host.ConnectAsync(owner.Id);
        await browser.InvokeAsync(LISTEN, true);

        HubConnection desktop = new HubConnectionBuilder()
            .WithUrl(new Uri(_host.Factory.Server.BaseAddress, DisplayTestHost.HUB_PATH), options =>
            {
                options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _host.Factory.Server.CreateHandler();
                options.AccessTokenProvider = () => Task.FromResult<string?>(owner.Id);
            })
            .Build();
        Task<bool> demand = NextAsync<bool>(desktop, DEMAND);
        try
        {
            await desktop.StartAsync();

            (await DisplayTestHost.WaitAsync(demand)).Should().BeTrue();
        }
        finally
        {
            await desktop.DisposeAsync();
        }
    }

    private static Task<T> NextAsync<T>(HubConnection connection, string method, Func<T, bool>? predicate = null)
    {
        TaskCompletionSource<T> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IDisposable subscription = connection.On<T>(method, payload =>
        {
            if (predicate is null || predicate(payload))
            {
                received.TrySetResult(payload);
            }
        });
        received.Task.ContinueWith(_ => subscription.Dispose(), TaskScheduler.Default);
        return received.Task;
    }
}
