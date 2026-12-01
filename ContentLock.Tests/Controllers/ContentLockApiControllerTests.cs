using Xunit;
using ContentLock.Controllers;
using ContentLock.Exceptions;
using ContentLock.Interfaces;
using ContentLock.Models.Backoffice;
using ContentLock.SignalR;
using FluentAssertions;
using System.Globalization;
using System.Security.Claims;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Umbraco.Cms.Core.Actions;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Security.Authorization;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Web.Common.Authorization;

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
    ) CreateController(IUser user, IAuthorizationService? authorization = null, ILocalizedTextService? localizedTextService = null)
    {
        if (authorization is null)
        {
            authorization = Substitute.For<IAuthorizationService>();
            authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<string>()).Returns(AuthorizationResult.Success());
        }

        var contentLockService = Substitute.For<IContentLockService>();
        if (localizedTextService is null)
        {
            localizedTextService = Substitute.For<ILocalizedTextService>();
            // Return a non-null string for any Localize call so ProblemDetailsBuilder doesn't receive nulls
            localizedTextService
                .Localize(default, default, default, default)
                .ReturnsForAnyArgs(call => $"{call.ArgAt<string?>(0)}.{call.ArgAt<string?>(1)}");
        }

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
            localizedTextService,
            hubContext,
            authorization);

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

    [Fact]
    public async Task LockContentAsync_WhenAnotherUserLocksItFirst_ReturnsTheAlreadyLockedBadRequest()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, hubAll, _) = CreateController(CreateUser(userKey));
        service.GetLockInfoAsync(contentKey, userKey).Returns(NotLocked());
        service.LockContentAsync(contentKey, userKey).ThrowsAsync(new ContentAlreadyLockedException(contentKey));

        var result = await controller.LockContentAsync(contentKey);

        var problem = result.Should().BeOfType<BadRequestObjectResult>().Which.Value.Should().BeOfType<ProblemDetails>().Subject;
        problem.Title.Should().Be("contentLockResponseTitles.unauthorized");
        problem.Detail.Should().Be("contentLockResponseDetails.contentAlreadyLocked");
        await hubAll.DidNotReceive().AddLockToClients(Arg.Any<ContentLockOverviewItem>());
    }

    [Fact]
    public async Task LockContentAsync_WhenKeyIsNotADocument_ReturnsBadRequest()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var (controller, service, hubAll, _) = CreateController(CreateUser(userKey));
        service.GetLockInfoAsync(contentKey, userKey).Returns(NotLocked());
        service.LockContentAsync(contentKey, userKey).ThrowsAsync(new ContentNotFoundException(contentKey));

        var result = await controller.LockContentAsync(contentKey);

        result.Should().BeOfType<BadRequestObjectResult>()
            .Which.Value.Should().BeOfType<ProblemDetails>()
            .Which.Detail.Should().Be("contentLockResponseDetails.contentNotFound");
        await hubAll.DidNotReceive().AddLockToClients(Arg.Any<ContentLockOverviewItem>());
    }

    [Fact]
    public async Task LockContentAsync_ChecksTheDocumentUpdatePermissionForThatPage()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<string>()).Returns(AuthorizationResult.Success());
        var (controller, service, _, _) = CreateController(CreateUser(userKey), authorization);
        service.GetLockInfoAsync(contentKey, userKey).Returns(NotLocked());
        service.LockContentAsync(contentKey, userKey).Returns(SampleOverviewItem(contentKey, userKey));

        (await controller.LockContentAsync(contentKey)).Should().BeOfType<OkObjectResult>();

        await authorization.Received(1).AuthorizeAsync(
            Arg.Any<ClaimsPrincipal>(),
            Arg.Is<object?>(resource => resource is ContentPermissionResource && ((ContentPermissionResource)resource).ContentKeys.Contains(contentKey)
                && ((ContentPermissionResource)resource).PermissionsToCheck.Contains(ActionUpdate.ActionLetter)),
            AuthorizationPolicies.ContentPermissionByResource);
    }

    [Fact]
    public async Task LockContentAsync_WhenTheUserMayNotUpdateThePage_ReturnsBadRequestWithoutLocking()
    {
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<string>()).Returns(AuthorizationResult.Failed());
        var (controller, service, hubAll, _) = CreateController(CreateUser(userKey), authorization);
        service.GetLockInfoAsync(contentKey, userKey).Returns(NotLocked());

        var result = await controller.LockContentAsync(contentKey);

        result.Should().BeOfType<BadRequestObjectResult>()
            .Which.Value.Should().BeOfType<ProblemDetails>()
            .Which.Detail.Should().Be("contentLockResponseDetails.deniedLock");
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

    [Fact]
    public async Task EveryResponseCode_HasATitleAndDetailInEveryLanguage()
    {
        var requested = new HashSet<(string Area, string Alias)>();
        var localizedTextService = Substitute.For<ILocalizedTextService>();
        localizedTextService.Localize(default, default, default, default).ReturnsForAnyArgs(call =>
        {
            requested.Add((call.ArgAt<string>(0), call.ArgAt<string>(1)));
            return "text";
        });
        var userKey = Guid.NewGuid();
        var contentKey = Guid.NewGuid();
        var denied = Substitute.For<IAuthorizationService>();
        denied.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<string>()).Returns(AuthorizationResult.Failed());

        await CreateController(CreateUser(userKey), denied, localizedTextService).controller.LockContentAsync(contentKey);

        var (controller, service, _, _) = CreateController(CreateUser(userKey), localizedTextService: localizedTextService);
        service.GetLockInfoAsync(contentKey, userKey).Returns(LockedBy(Guid.NewGuid()));
        await controller.LockContentAsync(contentKey);
        await controller.UnlockContentAsync(contentKey);
        await controller.BulkUnlockAsync([contentKey]);

        service.GetLockInfoAsync(contentKey, userKey).Returns(NotLocked());
        service.LockContentAsync(contentKey, userKey).ThrowsAsync(new ContentAlreadyLockedException(contentKey));
        await controller.LockContentAsync(contentKey);
        service.LockContentAsync(contentKey, userKey).ThrowsAsync(new ContentNotFoundException(contentKey));
        await controller.LockContentAsync(contentKey);

        var missing = new List<string>();
        foreach (var language in (string[])["en", "cy", "da", "fr", "it", "nl", "nb", "tr"])
        {
            var file = Path.Combine(AppContext.BaseDirectory, "lang", $"{language}.xml");
            if (!File.Exists(file))
            {
                missing.Add($"{language}.xml");
                continue;
            }

            var root = XDocument.Load(file).Root!;
            if (CultureInfo.GetCultureInfo((string)root.Attribute("culture")!).TwoLetterISOLanguageName != language)
            {
                missing.Add($"{language}.xml culture attribute");
            }

            missing.AddRange(requested
                .Where(code => string.IsNullOrWhiteSpace(root.Elements("area").Where(area => (string?)area.Attribute("alias") == code.Area)
                    .Elements("key").FirstOrDefault(key => (string?)key.Attribute("alias") == code.Alias)?.Value))
                .Select(code => $"{language}: {code.Area}/{code.Alias}"));
        }

        requested.Should().HaveCount(8);
        missing.Should().BeEmpty();
    }
}
