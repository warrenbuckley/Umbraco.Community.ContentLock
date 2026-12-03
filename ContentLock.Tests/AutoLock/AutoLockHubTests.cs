using System.Reflection;
using System.Security.Claims;
using ContentLock.AutoLock;
using ContentLock.Controllers;
using ContentLock.Interfaces;
using ContentLock.Models.Backoffice;
using ContentLock.Options;
using ContentLock.SignalR;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Umbraco.Cms.Core.Actions;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Security.Authorization;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Extensions;
using Xunit;

namespace ContentLock.Tests.AutoLock;

public class AutoLockHubTests
{
    private readonly IAutoLockService _autoLockService = Substitute.For<IAutoLockService>();
    private readonly IAuthorizationService _authorization = Substitute.For<IAuthorizationService>();

    public AutoLockHubTests()
        => _authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<string>()).Returns(AuthorizationResult.Success());

    private ContentLockHub CreateHub(string connectionId, Guid? userKey = null)
    {
        var caller = Substitute.For<HubCallerContext>();
        caller.ConnectionId.Returns(connectionId);
        if (userKey is { } key)
        {
            var identity = new ClaimsIdentity();
            identity.AddRequiredClaims("1", key, "editor", "Editor", null, null, "en-US", "stamp", [], []);
            caller.User.Returns(new ClaimsPrincipal(identity));
        }

        var contentLockService = Substitute.For<IContentLockService>();
        contentLockService.GetLockOverviewAsync().Returns(new ContentLockOverview { Items = [] });

        return new ContentLockHub(
            contentLockService,
            _autoLockService,
            _authorization,
            Substitute.For<IOptionsMonitor<ContentLockOptions>>(),
            Substitute.For<IHubContext<ContentLockHub, IContentLockHubEvents>>(),
            Substitute.For<IEventAggregator>(),
            Substitute.For<IUserService>(),
            NullLogger<ContentLockHub>.Instance)
        {
            Context = caller,
            Clients = Substitute.For<IHubCallerClients<IContentLockHubEvents>>(),
        };
    }

    [Fact]
    public async Task AutoLockMethods_WithoutBackofficeUser_DoNothing()
    {
        var hub = CreateHub("c1");

        (await hub.AcquireAutoLockAsync(Guid.NewGuid())).Should().BeFalse();
        await hub.AutoLockHeartbeatAsync(Guid.NewGuid());
        await hub.ReleaseAutoLockAsync(Guid.NewGuid());

        _autoLockService.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData(nameof(ContentLockHub.AcquireAutoLockAsync))]
    [InlineData(nameof(ContentLockHub.AutoLockHeartbeatAsync))]
    [InlineData(nameof(ContentLockHub.ReleaseAutoLockAsync))]
    public void AutoLockMethods_RequireTheSamePolicyAsTheLockApi(string method)
        => (typeof(ContentLockHub).GetMethod(method)!.GetCustomAttribute<AuthorizeAttribute>()?.Policy)
            .Should().Be(typeof(ContentLockApiControllerBase).GetCustomAttribute<AuthorizeAttribute>()!.Policy);

    [Fact]
    public async Task AcquireAutoLock_ChecksTheDocumentUpdatePermissionForThatPage()
    {
        var editor = Guid.NewGuid();
        var content = Guid.NewGuid();
        _autoLockService.AcquireAsync(content, editor, "c1").Returns(true);

        (await CreateHub("c1", editor).AcquireAutoLockAsync(content)).Should().BeTrue();

        await _authorization.Received(1).AuthorizeAsync(
            Arg.Any<ClaimsPrincipal>(),
            Arg.Is<object?>(resource => resource is ContentPermissionResource && ((ContentPermissionResource)resource).ContentKeys.Contains(content)
                && ((ContentPermissionResource)resource).PermissionsToCheck.Contains(ActionUpdate.ActionLetter)),
            AuthorizationPolicies.ContentPermissionByResource);
    }

    [Fact]
    public async Task AcquireAutoLock_WhenTheUserMayNotUpdateThePage_ReturnsFalseWithoutAcquiring()
    {
        _authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<string>()).Returns(AuthorizationResult.Failed());

        (await CreateHub("c1", Guid.NewGuid()).AcquireAutoLockAsync(Guid.NewGuid())).Should().BeFalse();

        await _autoLockService.DidNotReceiveWithAnyArgs().AcquireAsync(default, default, default);
    }

    [Fact]
    public async Task AutoLockHeartbeat_ReturnsWhetherTheCallerStillHoldsTheLock()
    {
        var editor = Guid.NewGuid();
        var content = Guid.NewGuid();
        _autoLockService.HeartbeatAsync(content, editor, "c1").Returns(true);

        (await CreateHub("c1", editor).AutoLockHeartbeatAsync(content)).Should().BeTrue();
    }

    [Fact]
    public async Task OnDisconnected_ReleasesAutoLocksOfThatConnection()
    {
        await CreateHub("c1").OnDisconnectedAsync(null);

        await _autoLockService.Received(1).ReleaseConnectionAsync("c1");
    }

    [Fact]
    public async Task OnDisconnected_WhenReleasingAutoLocksFails_StillRemovesTheUser()
    {
        var editor = Guid.NewGuid();
        var hub = CreateHub("c1", editor);
        await hub.OnConnectedAsync();
        _autoLockService.ReleaseConnectionAsync("c1").ThrowsAsync(new InvalidOperationException("db down"));

        var act = () => hub.OnDisconnectedAsync(null);

        await act.Should().ThrowAsync<InvalidOperationException>();
        await hub.Clients.All.Received(1).UserDisconnected(editor);
    }
}
