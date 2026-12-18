using Xunit;
using ContentLock.Controllers;
using ContentLock.Interfaces;
using ContentLock.Models.Backoffice;
using ContentLock.SignalR;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using ContentLock.Models;
using NSubstitute;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;

namespace ContentLock.Tests.Controllers;

/// <summary>
/// Unit tests for <see cref="ContentLockApiController"/>.
/// These tests validate authorization logic, permission checks, and SignalR broadcast calls
/// without spinning up a full ASP.NET Core host.
/// </summary>
public class ContentLockApiControllerTests
{
    // ──────────────────────────────────────────────────────────────────────────
    // Helpers
    // ──────────────────────────────────────────────────────────────────────────

    private static (
        ContentLockApiController controller,
        IContentLockService contentLockService,
        IContentLockHubEvents hubAllClients,
        IBackOfficeSecurityAccessor accessor
    ) CreateController(IUser? user)
    {
        var contentLockService = Substitute.For<IContentLockService>();

        var hubAllClients = Substitute.For<IContentLockHubEvents>();
        var hubClients = Substitute.For<IHubClients<IContentLockHubEvents>>();
        hubClients.All.Returns(hubAllClients);
        var hubContext = Substitute.For<IHubContext<ContentLockHub, IContentLockHubEvents>>();
        hubContext.Clients.Returns(hubClients);

        var backOfficeSecurity = Substitute.For<IBackOfficeSecurity>();
        backOfficeSecurity.CurrentUser.Returns(user);
        var accessor = Substitute.For<IBackOfficeSecurityAccessor>();
        accessor.BackOfficeSecurity.Returns(backOfficeSecurity);

        var controller = new ContentLockApiController(
            accessor,
            contentLockService,
            hubContext);

        return (controller, contentLockService, hubAllClients, accessor);
    }

    /// <summary>Creates an <see cref="IUser"/> mock with the given key and optional groups.</summary>
    private static IUser CreateUser(Guid userKey, bool hasUnlockerPermission = false)
    {
        var user = Substitute.For<IUser>();
        user.Key.Returns(userKey);
        user.Language.Returns("en");

        var group = Substitute.For<IReadOnlyUserGroup>();
        group.Permissions.Returns(
            hasUnlockerPermission
                ? (ISet<string>)new HashSet<string> { Constants.Permission }
                : (ISet<string>)new HashSet<string>()
        );
        user.Groups.Returns(new[] { group });

        return user;
    }

    private static ContentLockStatus LockedBy(Guid lockerKey, string lockerName = "Someone") =>
        new() { IsLocked = true, LockedByKey = lockerKey, LockedByName = lockerName };

    private static ContentLockOverviewItem SampleOverviewItem(Guid key, Guid lockedByKey) =>
        new()
        {
            Key = key,
            NodeName = "Home",
            ContentType = "home",
            CheckedOutBy = "Warren Buckley",
            CheckedOutByKey = lockedByKey,
        };

    // ──────────────────────────────────────────────────────────────────────────
    // LockContentAsync — the lock rules live in IContentLockService.TryLockContentAsync
    // (see ContentLockServiceTryLockTests); these tests only cover result → HTTP + SignalR.
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task LockContentAsync_WhenLocked_ReturnsOkAndBroadcasts()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, hubAll, _) = CreateController(CreateUser(userKey));
        var newLock = SampleOverviewItem(contentKey, userKey);
        service.TryLockContentAsync(contentKey, userKey).Returns(LockContentResult.Locked(newLock, []));

        var result = await controller.LockContentAsync(contentKey);

        var response = result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<LockContentResponseModel>().Subject;
        response.Key.Should().Be(contentKey);
        response.ReleasedLocks.Should().BeEmpty();
        await hubAll.Received(1).AddLockToClients(newLock);
        await hubAll.DidNotReceive().RemoveLocksToClients(Arg.Any<IEnumerable<Guid>>());
    }

    [Fact]
    public async Task LockContentAsync_WhenOlderLocksWereReleased_ReturnsThemAndBroadcastsTheirRemoval()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, hubAll, _) = CreateController(CreateUser(userKey));
        var newLock = SampleOverviewItem(contentKey, userKey);
        var released = SampleOverviewItem(Guid.NewGuid(), userKey);
        service.TryLockContentAsync(contentKey, userKey).Returns(LockContentResult.Locked(newLock, [released]));

        var result = await controller.LockContentAsync(contentKey);

        var response = result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<LockContentResponseModel>().Subject;
        response.ReleasedLocks.Should().ContainSingle().Which.Key.Should().Be(released.Key);
        await hubAll.Received(1).RemoveLocksToClients(
            Arg.Is<IEnumerable<Guid>>(keys => keys.SequenceEqual(new[] { released.Key })));
        await hubAll.Received(1).AddLockToClients(newLock);
    }

    [Fact]
    public async Task LockContentAsync_WhenLockLimitReached_ReturnsLockLimitProblemAndDoesNotBroadcast()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, hubAll, _) = CreateController(CreateUser(userKey));
        service.TryLockContentAsync(contentKey, userKey).Returns(LockContentResult.LockLimitReached(2));

        var result = await controller.LockContentAsync(contentKey);

        var problem = result.Should().BeOfType<BadRequestObjectResult>().Subject.Value.Should().BeOfType<ProblemDetails>().Subject;
        problem.Type.Should().Be(Constants.ProblemTypes.LockLimitReached);
        problem.Extensions.Should().ContainKey("maxLocksPerUser").WhoseValue.Should().Be(2);
        await hubAll.DidNotReceive().AddLockToClients(Arg.Any<ContentLockOverviewItem>());
    }

    [Fact]
    public async Task LockContentAsync_WhenPageAlreadyLockedByAnotherUser_ReturnsAlreadyLockedProblem()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, hubAll, _) = CreateController(CreateUser(userKey));
        service.TryLockContentAsync(contentKey, userKey)
            .Returns(LockContentResult.AlreadyLockedByAnotherUser(LockedBy(Guid.NewGuid(), "Bob")));

        var result = await controller.LockContentAsync(contentKey);

        var problem = ProblemFrom(result);
        problem.Type.Should().Be(Constants.ProblemTypes.AlreadyLocked);
        problem.Extensions.Should().ContainKey("lockedBy").WhoseValue.Should().Be("Bob");
        await hubAll.DidNotReceive().AddLockToClients(Arg.Any<ContentLockOverviewItem>());
    }

    [Fact]
    public async Task LockContentAsync_WithoutLockPermission_ReturnsLockDeniedProblemAndDoesNotBroadcast()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, hubAll, _) = CreateController(CreateUser(userKey));
        service.TryLockContentAsync(contentKey, userKey).Returns(LockContentResult.NotAllowed());

        var result = await controller.LockContentAsync(contentKey);

        var problem = ProblemFrom(result);
        problem.Type.Should().Be(Constants.ProblemTypes.LockDenied);
        problem.Detail.Should().Contain("Lock permission");
        await hubAll.DidNotReceive().AddLockToClients(Arg.Any<ContentLockOverviewItem>());
    }

    [Fact]
    public async Task LockContentAsync_UsesTheRuleCheckingServiceMethod()
    {
        // Regression guard: the endpoint must go through TryLockContentAsync, never the unchecked LockContentAsync
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, _, _) = CreateController(CreateUser(userKey));
        service.TryLockContentAsync(contentKey, userKey)
            .Returns(LockContentResult.Locked(SampleOverviewItem(contentKey, userKey), []));

        await controller.LockContentAsync(contentKey);

        await service.Received(1).TryLockContentAsync(contentKey, userKey);
        await service.DidNotReceive().LockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
    }

    // ──────────────────────────────────────────────────────────────────────────
    // UnlockContentAsync — the rules live in IContentLockService.TryUnlockContentAsync
    // (see ContentLockServiceTryUnlockTests); these tests only cover result → HTTP + SignalR.
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task UnlockContentAsync_WhenUnlocked_ReturnsOkAndBroadcasts()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, hubAll, _) = CreateController(CreateUser(userKey));
        service.TryUnlockContentAsync(contentKey, userKey).Returns(UnlockContentResult.Unlocked(LockedBy(userKey)));

        var result = await controller.UnlockContentAsync(contentKey);

        result.Should().BeOfType<OkResult>();
        await hubAll.Received(1).RemoveLockToClients(contentKey);
    }

    [Fact]
    public async Task UnlockContentAsync_WhenNotAllowed_ReturnsUnlockDeniedProblemAndDoesNotBroadcast()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, hubAll, _) = CreateController(CreateUser(userKey));
        service.TryUnlockContentAsync(contentKey, userKey)
            .Returns(UnlockContentResult.NotAllowed(LockedBy(Guid.NewGuid(), "Bob")));

        var result = await controller.UnlockContentAsync(contentKey);

        var problem = ProblemFrom(result);
        problem.Type.Should().Be(Constants.ProblemTypes.UnlockDenied);
        problem.Extensions.Should().ContainKey("lockedBy").WhoseValue.Should().Be("Bob");
        await hubAll.DidNotReceive().RemoveLockToClients(Arg.Any<Guid>());
    }

    [Fact]
    public async Task UnlockContentAsync_WhenNotLocked_ReturnsNotLockedProblemAndDoesNotBroadcast()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, hubAll, _) = CreateController(CreateUser(userKey));
        service.TryUnlockContentAsync(contentKey, userKey).Returns(UnlockContentResult.NotLocked());

        var result = await controller.UnlockContentAsync(contentKey);

        ProblemFrom(result).Type.Should().Be(Constants.ProblemTypes.NotLocked);
        await hubAll.DidNotReceive().RemoveLockToClients(Arg.Any<Guid>());
    }

    [Fact]
    public async Task UnlockContentAsync_UsesTheRuleCheckingServiceMethod()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, _, _) = CreateController(CreateUser(userKey));
        service.TryUnlockContentAsync(contentKey, userKey).Returns(UnlockContentResult.Unlocked(LockedBy(userKey)));

        await controller.UnlockContentAsync(contentKey);

        await service.Received(1).TryUnlockContentAsync(contentKey, userKey);
        await service.DidNotReceive().UnlockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
    }

    // ──────────────────────────────────────────────────────────────────────────
    // BulkUnlockAsync — the rules live in IContentLockService.TryBulkUnlockAsync
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task BulkUnlockAsync_WhenNotAllowed_ReturnsBulkUnlockDeniedProblemAndDoesNotBroadcast()
    {
        var userKey = Guid.NewGuid();
        var (controller, service, hubAll, _) = CreateController(CreateUser(userKey));
        var keys = new[] { Guid.NewGuid() };
        service.TryBulkUnlockAsync(keys, userKey).Returns(BulkUnlockResult.NotAllowed());

        var result = await controller.BulkUnlockAsync(keys);

        ProblemFrom(result).Type.Should().Be(Constants.ProblemTypes.BulkUnlockDenied);
        await hubAll.DidNotReceive().RemoveLocksToClients(Arg.Any<IEnumerable<Guid>>());
    }

    [Fact]
    public async Task BulkUnlockAsync_BroadcastsOnlyThePagesThatWereUnlocked()
    {
        var userKey = Guid.NewGuid();
        var (controller, service, hubAll, _) = CreateController(CreateUser(userKey, hasUnlockerPermission: true));
        var wasLocked = Guid.NewGuid();
        var wasNotLocked = Guid.NewGuid();
        var keys = new[] { wasLocked, wasNotLocked };
        service.TryBulkUnlockAsync(keys, userKey).Returns(BulkUnlockResult.Unlocked([wasLocked]));

        var result = await controller.BulkUnlockAsync(keys);

        result.Should().BeOfType<OkResult>();
        await hubAll.Received(1).RemoveLocksToClients(
            Arg.Is<IEnumerable<Guid>>(k => k.SequenceEqual(new[] { wasLocked })));
    }

    [Fact]
    public async Task BulkUnlockAsync_WhenNothingWasUnlocked_DoesNotBroadcast()
    {
        var userKey = Guid.NewGuid();
        var (controller, service, hubAll, _) = CreateController(CreateUser(userKey, hasUnlockerPermission: true));
        service.TryBulkUnlockAsync(Arg.Any<IEnumerable<Guid>>(), userKey).Returns(BulkUnlockResult.Unlocked([]));

        var result = await controller.BulkUnlockAsync([]);

        result.Should().BeOfType<OkResult>();
        await hubAll.DidNotReceive().RemoveLocksToClients(Arg.Any<IEnumerable<Guid>>());
    }

    // ──────────────────────────────────────────────────────────────────────────
    // No backoffice user: every endpoint returns 401 and never calls the service
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AllEndpoints_WithoutABackofficeUser_ReturnUnauthorized()
    {
        var (controller, service, _, _) = CreateController(user: null);

        (await controller.LockContentAsync(Guid.NewGuid())).Should().BeOfType<UnauthorizedResult>();
        (await controller.UnlockContentAsync(Guid.NewGuid())).Should().BeOfType<UnauthorizedResult>();
        (await controller.BulkUnlockAsync([Guid.NewGuid()])).Should().BeOfType<UnauthorizedResult>();

        service.ReceivedCalls().Should().BeEmpty();
    }

    private static ProblemDetails ProblemFrom(IActionResult result) =>
        result.Should().BeOfType<BadRequestObjectResult>().Subject.Value.Should().BeOfType<ProblemDetails>().Subject;
}
