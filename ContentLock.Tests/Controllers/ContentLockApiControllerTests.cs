using Xunit;
using ContentLock.Controllers;
using ContentLock.Interfaces;
using ContentLock.Models.Backoffice;
using ContentLock.SignalR;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ContentLock.Options;
using NSubstitute;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;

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
    ) CreateController(IUser user, ContentLockOptions.LockLimitOptions? lockLimit = null)
    {
        var contentLockService = Substitute.For<IContentLockService>();
        var localizedTextService = Substitute.For<ILocalizedTextService>();
        // Return a non-null string for any Localize call so ProblemDetailsBuilder doesn't receive nulls
        localizedTextService
            .Localize(default, default, default, default)
            .ReturnsForAnyArgs("Localized error message");

        var hubAllClients = Substitute.For<IContentLockHubEvents>();
        var hubClients = Substitute.For<IHubClients<IContentLockHubEvents>>();
        hubClients.All.Returns(hubAllClients);
        var hubContext = Substitute.For<IHubContext<ContentLockHub, IContentLockHubEvents>>();
        hubContext.Clients.Returns(hubClients);

        var backOfficeSecurity = Substitute.For<IBackOfficeSecurity>();
        backOfficeSecurity.CurrentUser.Returns(user);
        var accessor = Substitute.For<IBackOfficeSecurityAccessor>();
        accessor.BackOfficeSecurity.Returns(backOfficeSecurity);

        var options = new ContentLockOptions { LockLimit = lockLimit ?? new() };
        var optionsMonitor = Substitute.For<IOptionsMonitor<ContentLockOptions>>();
        optionsMonitor.CurrentValue.Returns(options);

        var controller = new ContentLockApiController(
            accessor,
            contentLockService,
            localizedTextService,
            hubContext,
            optionsMonitor);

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

    private static ContentLockStatus NotLocked() =>
        new() { IsLocked = false };

    private static ContentLockStatus LockedBy(Guid lockerKey) =>
        new() { IsLocked = true, LockedByKey = lockerKey };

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
    // LockContentAsync
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task LockContentAsync_WhenPageNotLocked_ReturnsOkAndBroadcasts()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var user = CreateUser(userKey);
        var (controller, service, hubAll, _) = CreateController(user);

        service.GetLockInfoAsync(contentKey, userKey).Returns(NotLocked());
        var overviewItem = SampleOverviewItem(contentKey, userKey);
        service.LockContentAsync(contentKey, userKey).Returns(overviewItem);

        var result = await controller.LockContentAsync(contentKey);

        result.Should().BeOfType<OkObjectResult>();
        await service.Received(1).LockContentAsync(contentKey, userKey);
        await hubAll.Received(1).AddLockToClients(overviewItem);
    }

    [Fact]
    public async Task LockContentAsync_WhenPageAlreadyLockedBySelf_ReturnsOkAndBroadcasts()
    {
        // Attempting to re-lock a page you already locked should succeed (idempotent in UI flow)
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var user = CreateUser(userKey);
        var (controller, service, hubAll, _) = CreateController(user);

        // Page is locked by the SAME user
        service.GetLockInfoAsync(contentKey, userKey).Returns(LockedBy(userKey));
        var overviewItem = SampleOverviewItem(contentKey, userKey);
        service.LockContentAsync(contentKey, userKey).Returns(overviewItem);

        var result = await controller.LockContentAsync(contentKey);

        result.Should().BeOfType<OkObjectResult>();
        await service.Received(1).LockContentAsync(contentKey, userKey);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // LockContentAsync — lock limit (#138)
    // ──────────────────────────────────────────────────────────────────────────

    private static ContentLockOverviewItem HeldLock(Guid lockedByKey, int minutesAgo) =>
        new()
        {
            Key = Guid.NewGuid(),
            NodeName = $"Page locked {minutesAgo} minutes ago",
            ContentType = "page",
            CheckedOutBy = "Someone",
            CheckedOutByKey = lockedByKey,
            LockedAtDate = DateTime.Now.AddMinutes(-minutesAgo),
        };

    private static ContentLockOptions.LockLimitOptions Limit(int max, ContentLockOptions.LockLimitBehaviour behaviour) =>
        new() { MaxLocksPerUser = max, WhenLimitReached = behaviour };

    [Fact]
    public async Task LockContentAsync_WhenNoLimitConfigured_DoesNotReadTheLockOverview()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, _, _) = CreateController(CreateUser(userKey));
        service.GetLockInfoAsync(contentKey, userKey).Returns(NotLocked());
        service.LockContentAsync(contentKey, userKey).Returns(SampleOverviewItem(contentKey, userKey));

        var result = await controller.LockContentAsync(contentKey);

        result.Should().BeOfType<OkObjectResult>();
        await service.DidNotReceive().GetLockOverviewAsync();
    }

    [Fact]
    public async Task LockContentAsync_AtLimit_Reject_ReturnsLockLimitProblemAndDoesNotLock()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, hubAll, _) = CreateController(
            CreateUser(userKey), Limit(2, ContentLockOptions.LockLimitBehaviour.Reject));
        service.GetLockInfoAsync(contentKey, userKey).Returns(NotLocked());
        service.GetLockOverviewAsync().Returns(new ContentLockOverview
        {
            TotalResults = 2,
            Items = [HeldLock(userKey, 10), HeldLock(userKey, 5)],
        });

        var result = await controller.LockContentAsync(contentKey);

        var badRequest = result.Should().BeOfType<BadRequestObjectResult>().Subject;
        var problem = badRequest.Value.Should().BeOfType<ProblemDetails>().Subject;
        problem.Type.Should().Be(Constants.ProblemTypes.LockLimitReached);
        problem.Extensions.Should().ContainKey("maxLocksPerUser").WhoseValue.Should().Be(2);

        await service.DidNotReceive().LockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await service.DidNotReceive().UnlockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await hubAll.DidNotReceive().AddLockToClients(Arg.Any<ContentLockOverviewItem>());
    }

    [Fact]
    public async Task LockContentAsync_AtLimit_ReleaseOldest_ReleasesOldestThenLocks()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var oldest = HeldLock(userKey, 10);
        var newer = HeldLock(userKey, 5);
        var (controller, service, hubAll, _) = CreateController(
            CreateUser(userKey), Limit(2, ContentLockOptions.LockLimitBehaviour.ReleaseOldest));
        service.GetLockInfoAsync(contentKey, userKey).Returns(NotLocked());
        service.GetLockOverviewAsync().Returns(new ContentLockOverview { TotalResults = 2, Items = [newer, oldest] });
        var newLock = SampleOverviewItem(contentKey, userKey);
        service.LockContentAsync(contentKey, userKey).Returns(newLock);

        var result = await controller.LockContentAsync(contentKey);

        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        var response = ok.Value.Should().BeOfType<LockContentResponseModel>().Subject;
        response.Key.Should().Be(contentKey);
        response.ReleasedLocks.Should().ContainSingle().Which.Key.Should().Be(oldest.Key);

        await service.Received(1).UnlockContentAsync(oldest.Key, userKey);
        await service.DidNotReceive().UnlockContentAsync(newer.Key, Arg.Any<Guid>());
        await hubAll.Received(1).RemoveLocksToClients(
            Arg.Is<IEnumerable<Guid>>(keys => keys.SequenceEqual(new[] { oldest.Key })));
        await hubAll.Received(1).AddLockToClients(newLock);
    }

    [Fact]
    public async Task LockContentAsync_AtLimit_AppliesToUsersWithTheUnlockerPermissionToo()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, _, _) = CreateController(
            CreateUser(userKey, hasUnlockerPermission: true), Limit(1, ContentLockOptions.LockLimitBehaviour.Reject));
        service.GetLockInfoAsync(contentKey, userKey).Returns(NotLocked());
        service.GetLockOverviewAsync().Returns(new ContentLockOverview { TotalResults = 1, Items = [HeldLock(userKey, 1)] });

        var result = await controller.LockContentAsync(contentKey);

        result.Should().BeOfType<BadRequestObjectResult>();
        await service.DidNotReceive().LockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
    }

    [Fact]
    public async Task LockContentAsync_UnderLimit_ReturnsNoReleasedLocks()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, _, _) = CreateController(
            CreateUser(userKey), Limit(2, ContentLockOptions.LockLimitBehaviour.ReleaseOldest));
        service.GetLockInfoAsync(contentKey, userKey).Returns(NotLocked());
        service.GetLockOverviewAsync().Returns(new ContentLockOverview { TotalResults = 1, Items = [HeldLock(userKey, 1)] });
        service.LockContentAsync(contentKey, userKey).Returns(SampleOverviewItem(contentKey, userKey));

        var result = await controller.LockContentAsync(contentKey);

        var response = result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<LockContentResponseModel>().Subject;
        response.ReleasedLocks.Should().BeEmpty();
        await service.DidNotReceive().UnlockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
    }

    [Fact]
    public async Task LockContentAsync_WhenPageAlreadyLockedByAnotherUser_ReturnsBadRequest()
    {
        var currentUserKey = Guid.NewGuid();
        var otherUserKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var user = CreateUser(currentUserKey);
        var (controller, service, hubAll, _) = CreateController(user);

        // Page is locked by a DIFFERENT user
        service.GetLockInfoAsync(contentKey, currentUserKey).Returns(LockedBy(otherUserKey));

        var result = await controller.LockContentAsync(contentKey);

        result.Should().BeOfType<BadRequestObjectResult>();
        await service.DidNotReceive().LockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await hubAll.DidNotReceive().AddLockToClients(Arg.Any<ContentLockOverviewItem>());
    }

    // ──────────────────────────────────────────────────────────────────────────
    // UnlockContentAsync
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task UnlockContentAsync_WhenLockedBySelf_ReturnsOkAndBroadcasts()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var user = CreateUser(userKey, hasUnlockerPermission: false);
        var (controller, service, hubAll, _) = CreateController(user);

        service.GetLockInfoAsync(contentKey, userKey).Returns(LockedBy(userKey));

        var result = await controller.UnlockContentAsync(contentKey);

        result.Should().BeOfType<OkObjectResult>();
        await service.Received(1).UnlockContentAsync(contentKey, userKey);
        await hubAll.Received(1).RemoveLockToClients(contentKey);
    }

    [Fact]
    public async Task UnlockContentAsync_WhenLockedByOtherUser_WithoutPermission_ReturnsBadRequest()
    {
        var currentUserKey = Guid.NewGuid();
        var otherUserKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var user = CreateUser(currentUserKey, hasUnlockerPermission: false);
        var (controller, service, hubAll, _) = CreateController(user);

        service.GetLockInfoAsync(contentKey, currentUserKey).Returns(LockedBy(otherUserKey));

        var result = await controller.UnlockContentAsync(contentKey);

        result.Should().BeOfType<BadRequestObjectResult>();
        await service.DidNotReceive().UnlockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await hubAll.DidNotReceive().RemoveLockToClients(Arg.Any<Guid>());
    }

    [Fact]
    public async Task UnlockContentAsync_WhenLockedByOtherUser_WithUnlockerPermission_ReturnsOk()
    {
        var currentUserKey = Guid.NewGuid();
        var otherUserKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        // Current user has the ContentLock.Unlocker granular permission
        var user = CreateUser(currentUserKey, hasUnlockerPermission: true);
        var (controller, service, hubAll, _) = CreateController(user);

        service.GetLockInfoAsync(contentKey, currentUserKey).Returns(LockedBy(otherUserKey));

        var result = await controller.UnlockContentAsync(contentKey);

        result.Should().BeOfType<OkObjectResult>();
        await service.Received(1).UnlockContentAsync(contentKey, currentUserKey);
        await hubAll.Received(1).RemoveLockToClients(contentKey);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // BulkUnlockAsync
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task BulkUnlockAsync_WithoutUnlockerPermission_ReturnsBadRequest()
    {
        var userKey = Guid.NewGuid();
        var user = CreateUser(userKey, hasUnlockerPermission: false);
        var (controller, service, hubAll, _) = CreateController(user);

        var keys = new[] { Guid.NewGuid(), Guid.NewGuid() };

        var result = await controller.BulkUnlockAsync(keys);

        result.Should().BeOfType<BadRequestObjectResult>();
        await service.DidNotReceive().UnlockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await hubAll.DidNotReceive().RemoveLocksToClients(Arg.Any<IEnumerable<Guid>>());
    }

    [Fact]
    public async Task BulkUnlockAsync_WithUnlockerPermission_UnlocksAllAndBroadcasts()
    {
        var userKey = Guid.NewGuid();
        var user = CreateUser(userKey, hasUnlockerPermission: true);
        var (controller, service, hubAll, _) = CreateController(user);

        var keys = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };

        var result = await controller.BulkUnlockAsync(keys);

        result.Should().BeOfType<OkResult>();
        // Each key should be unlocked individually
        foreach (var key in keys)
        {
            await service.Received(1).UnlockContentAsync(key, userKey);
        }
        // A single broadcast for all keys
        await hubAll.Received(1).RemoveLocksToClients(Arg.Is<IEnumerable<Guid>>(k => k.SequenceEqual(keys)));
    }

    [Fact]
    public async Task BulkUnlockAsync_WithEmptyList_WithUnlockerPermission_ReturnsOkWithNoUnlocks()
    {
        var userKey = Guid.NewGuid();
        var user = CreateUser(userKey, hasUnlockerPermission: true);
        var (controller, service, hubAll, _) = CreateController(user);

        var result = await controller.BulkUnlockAsync(Enumerable.Empty<Guid>());

        result.Should().BeOfType<OkResult>();
        await service.DidNotReceive().UnlockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
    }
}
