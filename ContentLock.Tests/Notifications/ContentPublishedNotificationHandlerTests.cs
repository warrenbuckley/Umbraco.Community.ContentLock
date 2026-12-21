using Xunit;
using ContentLock.Interfaces;
using ContentLock.Models.Backoffice;
using ContentLock.Notifications;
using ContentLock.Options;
using ContentLock.SignalR;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Services;

namespace ContentLock.Tests.Notifications;

/// <summary>
/// Unit tests for <see cref="ContentPublishedNotificationHandler"/> (issue #126).
/// The publisher is taken from <see cref="IContent.PublisherId"/>, which Umbraco sets on every
/// publish path: interactive, publish with descendants (background job) and scheduled publishing.
/// </summary>
public class ContentPublishedNotificationHandlerTests
{
    private sealed class User
    {
        public required int Id { get; init; }
        public required Guid Key { get; init; }
    }

    private static readonly User Alice = new() { Id = 10, Key = Guid.NewGuid() };
    private static readonly User Bob = new() { Id = 20, Key = Guid.NewGuid() };

    private sealed class World
    {
        public required ContentPublishedNotificationHandler Handler { get; init; }
        public required IContentLockService Service { get; init; }
        public required IContentLockHubEvents HubAll { get; init; }
        public required ContentLockOptions Options { get; init; }
    }

    private static World CreateWorld(bool unlockOnPublish = true)
    {
        var service = Substitute.For<IContentLockService>();

        var hubAll = Substitute.For<IContentLockHubEvents>();
        var hubClients = Substitute.For<IHubClients<IContentLockHubEvents>>();
        hubClients.All.Returns(hubAll);
        var hubContext = Substitute.For<IHubContext<ContentLockHub, IContentLockHubEvents>>();
        hubContext.Clients.Returns(hubClients);

        var resolver = Substitute.For<IUserIdKeyResolver>();
        resolver.GetAsync(Alice.Id).Returns(Alice.Key);
        resolver.GetAsync(Bob.Id).Returns(Bob.Key);

        var options = new ContentLockOptions { UnlockOnPublish = unlockOnPublish };
        var optionsMonitor = Substitute.For<IOptionsMonitor<ContentLockOptions>>();
        optionsMonitor.CurrentValue.Returns(_ => options);

        var handler = new ContentPublishedNotificationHandler(
            service,
            hubContext,
            resolver,
            optionsMonitor,
            NullLogger<ContentPublishedNotificationHandler>.Instance);

        return new World { Handler = handler, Service = service, HubAll = hubAll, Options = options };
    }

    private static ContentPublishedNotification Published(params (Guid contentKey, int? publisherId)[] items)
    {
        var contents = items.Select(item =>
        {
            var content = Substitute.For<IContent>();
            content.Key.Returns(item.contentKey);
            content.PublisherId.Returns(item.publisherId);
            return content;
        }).ToList(); // the same instances every time, as Umbraco sends
        return new ContentPublishedNotification(contents, new EventMessages());
    }

    /// <summary>Sends both notifications with the same content, as Umbraco does when content is really published.</summary>
    private static async Task PublishAsync(World world, ContentPublishedNotification published)
    {
        foreach (var content in published.PublishedEntities)
        {
            world.Handler.Handle(new ContentPublishingNotification(content, new EventMessages()));
        }

        await world.Handler.HandleAsync(published, CancellationToken.None);
    }

    private static ContentLockOverview Locks(params (Guid contentKey, User lockedBy)[] locks) =>
        new()
        {
            TotalResults = locks.Length,
            Items = locks.Select(l => new ContentLockOverviewItem
            {
                Key = l.contentKey,
                NodeName = "Page",
                ContentType = "page",
                CheckedOutBy = "Someone",
                CheckedOutByKey = l.lockedBy.Key,
            }).ToList(),
        };

    [Fact]
    public async Task WhenOptionDisabled_DoesNothing()
    {
        var page = Guid.NewGuid();
        var world = CreateWorld(unlockOnPublish: false);
        world.Service.GetLockOverviewAsync().Returns(Locks((page, Alice)));

        await PublishAsync(world, Published((page, Alice.Id)));

        await world.Service.DidNotReceive().GetLockOverviewAsync();
        await world.Service.DidNotReceive().UnlockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await world.HubAll.DidNotReceive().RemoveLocksToClients(Arg.Any<IEnumerable<Guid>>());
    }

    [Fact]
    public async Task WhenPublisherHoldsTheLock_UnlocksAndBroadcasts()
    {
        var page = Guid.NewGuid();
        var world = CreateWorld();
        world.Service.GetLockOverviewAsync().Returns(Locks((page, Alice)));

        await PublishAsync(world, Published((page, Alice.Id)));

        await world.Service.Received(1).UnlockContentAsync(page, Alice.Key);
        await world.HubAll.Received(1).RemoveLocksToClients(
            Arg.Is<IEnumerable<Guid>>(keys => keys.SequenceEqual(new[] { page })));
    }

    [Fact]
    public async Task WhenPublishedContentIsNotLocked_DoesNothing()
    {
        var world = CreateWorld();
        world.Service.GetLockOverviewAsync().Returns(Locks((Guid.NewGuid(), Alice)));

        await PublishAsync(world, Published((Guid.NewGuid(), Alice.Id)));

        await world.Service.DidNotReceive().UnlockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await world.HubAll.DidNotReceive().RemoveLocksToClients(Arg.Any<IEnumerable<Guid>>());
    }

    [Fact]
    public async Task WhenPublishingBranch_OnlyPublishersOwnLocksAreRemoved()
    {
        // Alice publishes a branch; Bob has a descendant locked.
        // This runs as a background job in Umbraco 17+, with no backoffice user available.
        var parent = Guid.NewGuid();
        var childLockedByBob = Guid.NewGuid();
        var world = CreateWorld();
        world.Service.GetLockOverviewAsync().Returns(Locks((parent, Alice), (childLockedByBob, Bob)));

        await PublishAsync(
            world,
            Published((parent, Alice.Id), (childLockedByBob, Alice.Id)));

        await world.Service.Received(1).UnlockContentAsync(parent, Alice.Key);
        await world.Service.DidNotReceive().UnlockContentAsync(childLockedByBob, Arg.Any<Guid>());
        await world.HubAll.Received(1).RemoveLocksToClients(
            Arg.Is<IEnumerable<Guid>>(keys => keys.SequenceEqual(new[] { parent })));
    }

    [Fact]
    public async Task WhenPublishedByAnotherUser_KeepsTheLockAndDoesNotBroadcast()
    {
        var page = Guid.NewGuid();
        var world = CreateWorld();
        world.Service.GetLockOverviewAsync().Returns(Locks((page, Bob)));

        await PublishAsync(world, Published((page, Alice.Id)));

        await world.Service.DidNotReceive().UnlockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await world.HubAll.DidNotReceive().RemoveLocksToClients(Arg.Any<IEnumerable<Guid>>());
    }

    [Fact]
    public async Task WhenScheduledPublishRunsAsTheLockHolder_Unlocks()
    {
        // Scheduled publishing publishes as the user who last saved the content (WriterId)
        var page = Guid.NewGuid();
        var world = CreateWorld();
        world.Service.GetLockOverviewAsync().Returns(Locks((page, Bob)));

        await PublishAsync(world, Published((page, Bob.Id)));

        await world.Service.Received(1).UnlockContentAsync(page, Bob.Key);
    }

    [Fact]
    public async Task WhenPublisherIsUnknown_KeepsTheLock()
    {
        var page = Guid.NewGuid();
        var world = CreateWorld();
        world.Service.GetLockOverviewAsync().Returns(Locks((page, Alice)));

        // No publisher id at all, and a publisher id that does not resolve to a user
        await PublishAsync(world, Published((page, null)));
        await PublishAsync(world, Published((page, 999)));

        await world.Service.DidNotReceive().UnlockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await world.HubAll.DidNotReceive().RemoveLocksToClients(Arg.Any<IEnumerable<Guid>>());
    }

    [Fact]
    public async Task WhenOneUnlockFails_OthersAreStillUnlockedAndBroadcast()
    {
        var failing = Guid.NewGuid();
        var ok = Guid.NewGuid();
        var world = CreateWorld();
        world.Service.GetLockOverviewAsync().Returns(Locks((failing, Alice), (ok, Alice)));
        world.Service.UnlockContentAsync(failing, Alice.Key).ThrowsAsync(new InvalidOperationException("db down"));

        await PublishAsync(world, Published((failing, Alice.Id), (ok, Alice.Id)));

        await world.Service.Received(1).UnlockContentAsync(ok, Alice.Key);
        await world.HubAll.Received(1).RemoveLocksToClients(
            Arg.Is<IEnumerable<Guid>>(keys => keys.SequenceEqual(new[] { ok })));
    }

    [Fact]
    public async Task OptionIsReadOnEveryPublish_SoChangesApplyWithoutRestart()
    {
        var page = Guid.NewGuid();
        var world = CreateWorld(unlockOnPublish: false);
        world.Service.GetLockOverviewAsync().Returns(Locks((page, Alice)));

        await PublishAsync(world, Published((page, Alice.Id)));
        await world.Service.DidNotReceive().UnlockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());

        world.Options.UnlockOnPublish = true;
        await PublishAsync(world, Published((page, Alice.Id)));
        await world.Service.Received(1).UnlockContentAsync(page, Alice.Key);
    }

    [Fact]
    public async Task WhenContentWasNotReallyPublished_KeepsTheLock()
    {
        // A sort, or republishing a parent, sends only the published notification, with the last publisher's id (#198)
        var page = Guid.NewGuid();
        var world = CreateWorld();
        world.Service.GetLockOverviewAsync().Returns(Locks((page, Alice)));

        await world.Handler.HandleAsync(Published((page, Alice.Id)), CancellationToken.None);

        await world.Service.DidNotReceive().UnlockContentAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await world.HubAll.DidNotReceive().RemoveLocksToClients(Arg.Any<IEnumerable<Guid>>());
    }
}
