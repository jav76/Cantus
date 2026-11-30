using System.Net;
using Cantus.Core.Models;
using Cantus.Infrastructure.Persistence.Entities;
using Cantus.Server.Hubs;
using Cantus.Server.Tests.TestSupport;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Xunit;

namespace Cantus.Server.Tests.Endpoints;

/// <summary>
/// A paired screen removes itself with its own Display token: the same outcome as its owner
/// revoking it, while every other Display and the owner's Session are left alone.
/// </summary>
public sealed class DisplayLeaveEndpointTests : IClassFixture<WebApplicationFactory<Program>>, IAsyncLifetime
{
    private const string LEAVE_PATH = DisplayTestHost.DISPLAYS_PATH + "/self";

    private readonly DisplayTestHost _host;

    public DisplayLeaveEndpointTests(WebApplicationFactory<Program> factory)
    {
        _host = new DisplayTestHost(factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _host.DisposeAsync().AsTask();

    [Fact]
    public async Task Leave_WithDisplayToken_RemovesOnlyThatDisplayAndTellsTheOwner()
    {
        UserSessionEntity owner = await _host.Store.SeedSessionAsync("Owner");
        CreatedDisplay tv = await _host.Store.CreateDisplayService().CreateAsync(owner.Id, "TV");
        CreatedDisplay kitchen = await _host.Store.CreateDisplayService().CreateAsync(owner.Id, "Kitchen");
        HubConnection ownerConnection = await _host.ConnectAsync(owner.Id);
        HubConnection tvConnection = await _host.ConnectDisplayAsync(tv);
        HubConnection kitchenConnection = await _host.ConnectDisplayAsync(kitchen);
        Task displaysChanged = DisplaysChangedAsync(ownerConnection);
        Task<Exception?> tvClosed = ClosedAsync(tvConnection);

        HttpResponseMessage response = await _host
            .CreateClient(DisplayTestHost.DISPLAY_COOKIE, tv.Token)
            .DeleteAsync(LEAVE_PATH);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await DisplayTestHost.WaitAsync(displaysChanged);
        await DisplayTestHost.WaitAsync(tvClosed);
        (await _host.Store.CreateDisplayService().ValidateAsync(tv.Token)).Should().BeNull();
        (await _host.Store.CreateDisplayService().ValidateAsync(kitchen.Token)).Should().NotBeNull();
        kitchenConnection.State.Should().Be(HubConnectionState.Connected);
        ownerConnection.State.Should().Be(HubConnectionState.Connected);
        (await _host.Store.SessionExistsAsync(owner.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task Leave_Again_IsUnauthorizedBecauseTheTokenIsGone()
    {
        UserSessionEntity owner = await _host.Store.SeedSessionAsync("Owner");
        CreatedDisplay tv = await _host.Store.CreateDisplayService().CreateAsync(owner.Id, "TV");
        HttpClient display = _host.CreateClient(DisplayTestHost.DISPLAY_COOKIE, tv.Token);
        (await display.DeleteAsync(LEAVE_PATH)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        HttpResponseMessage again = await display.DeleteAsync(LEAVE_PATH);

        again.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Leave_WithSession_IsForbiddenAndRemovesNothing()
    {
        UserSessionEntity owner = await _host.Store.SeedSessionAsync("Owner");
        CreatedDisplay tv = await _host.Store.CreateDisplayService().CreateAsync(owner.Id, "TV");

        HttpResponseMessage response = await _host
            .CreateClient(DisplayTestHost.SESSION_COOKIE, owner.Id)
            .DeleteAsync(LEAVE_PATH);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "a Session is not a Display");
        (await _host.Store.CreateDisplayService().ValidateAsync(tv.Token)).Should().NotBeNull();
        (await _host.Store.SessionExistsAsync(owner.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task Leave_WithoutCredential_IsUnauthorized()
    {
        HttpResponseMessage response = await _host.CreateClient().DeleteAsync(LEAVE_PATH);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private static Task DisplaysChangedAsync(HubConnection connection)
    {
        TaskCompletionSource notified = new(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On(nameof(IPlaybackClient.ReceiveDisplaysChanged), () => notified.TrySetResult());
        return notified.Task;
    }

    private static Task<Exception?> ClosedAsync(HubConnection connection)
    {
        TaskCompletionSource<Exception?> closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += exception =>
        {
            closed.TrySetResult(exception);
            return Task.CompletedTask;
        };
        return closed.Task;
    }
}
