using ContentLock.Exceptions;
using ContentLock.Interfaces;
using ContentLock.Models.Backoffice;
using ContentLock.Models.Database;
using ContentLock.Notifications;
using ContentLock.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.Scoping;
using Xunit;

namespace ContentLock.Tests.Services;

/// <summary>
/// Unit tests for <see cref="ContentLockService"/>'s notification-publishing behaviour.
/// The DB-backed lock/unlock logic is exercised against a real SQLite database
/// (<see cref="SqliteContentLocks"/>); the extracted `PublishXAsync` methods
/// depend solely on IUserService and IEventAggregator.
/// </summary>
public class ContentLockServiceTests : IDisposable
{
    private static readonly Guid Content = Guid.NewGuid();
    private static readonly Guid Editor = Guid.NewGuid();
    private static readonly Guid Holder = Guid.NewGuid();

    private readonly SqliteContentLocks _database = new();
    private readonly IAuditService _audit = Substitute.For<IAuditService>();
    private readonly IEventAggregator _events = Substitute.For<IEventAggregator>();
    private readonly IEntityService _entities = Substitute.For<IEntityService>();

    public ContentLockServiceTests()
        => _entities.Get(Arg.Any<Guid>(), UmbracoObjectTypes.Document).Returns(Substitute.For<IDocumentEntitySlim>());

    public void Dispose() => _database.Dispose();

    private ContentLockService CreateLockingService(SqliteContentLocks? database = null) => new(
        NullLogger<ContentLockService>.Instance,
        (database ?? _database).ScopeProvider,
        Substitute.For<IUserService>(),
        _audit,
        Substitute.For<IUserIdKeyResolver>(),
        Substitute.For<IIdKeyMap>(),
        _entities,
        _events);

    private static (
        ContentLockService service,
        IEventAggregator eventAggregator,
        IUserService userService
    ) CreateService()
    {
        var logger = NullLogger<ContentLockService>.Instance;
        var scopeProvider = Substitute.For<IScopeProvider>();
        var userService = Substitute.For<IUserService>();
        var auditService = Substitute.For<IAuditService>();
        var userIdKeyResolver = Substitute.For<IUserIdKeyResolver>();
        var idKeyMap = Substitute.For<IIdKeyMap>();
        var entityService = Substitute.For<IEntityService>();
        var eventAggregator = Substitute.For<IEventAggregator>();

        var service = new ContentLockService(
            logger,
            scopeProvider,
            userService,
            auditService,
            userIdKeyResolver,
            idKeyMap,
            entityService,
            eventAggregator);

        return (service, eventAggregator, userService);
    }

    private static ContentLockOverviewItem CreateLockItem() => new()
    {
        Key = Guid.NewGuid(),
        NodeName = "Home",
        ContentType = "home",
        CheckedOutBy = "Some User",
        CheckedOutByKey = Guid.NewGuid(),
    };

    [Fact]
    public async Task PublishContentLockedAsync_PublishesNotificationWithLockItem()
    {
        var (service, eventAggregator, _) = CreateService();
        var lockItem = CreateLockItem();

        await service.PublishContentLockedAsync(lockItem);

        await eventAggregator.Received(1).PublishAsync(
            Arg.Is<ContentLockedNotification>(n => n.LockItem == lockItem),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PublishContentLockedAsync_WhenEventAggregatorThrows_DoesNotThrow()
    {
        var (service, eventAggregator, _) = CreateService();
        eventAggregator
            .PublishAsync(Arg.Any<ContentLockedNotification>(), Arg.Any<CancellationToken>())
            .ThrowsForAnyArgs(new InvalidOperationException("Handler boom"));

        var act = async () => await service.PublishContentLockedAsync(CreateLockItem());

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task PublishContentUnlockedAsync_ResolvesUserNameAndPublishesNotification()
    {
        var (service, eventAggregator, userService) = CreateService();
        var contentKey = Guid.NewGuid();
        var userKey = Guid.NewGuid();

        var user = Substitute.For<IUser>();
        user.Name.Returns("Jane Editor");
        userService.GetAsync(userKey).Returns(user);

        await service.PublishContentUnlockedAsync(contentKey, userKey);

        await eventAggregator.Received(1).PublishAsync(
            Arg.Is<ContentUnlockedNotification>(n =>
                n.ContentKey == contentKey &&
                n.UnlockedByUserKey == userKey &&
                n.UnlockedByUserName == "Jane Editor"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PublishContentUnlockedAsync_WhenUserNotFound_UsesUnknown()
    {
        var (service, eventAggregator, userService) = CreateService();
        var contentKey = Guid.NewGuid();
        var userKey = Guid.NewGuid();

        userService.GetAsync(userKey).Returns((IUser?)null);

        await service.PublishContentUnlockedAsync(contentKey, userKey);

        await eventAggregator.Received(1).PublishAsync(
            Arg.Is<ContentUnlockedNotification>(n => n.UnlockedByUserName == "Unknown"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PublishContentUnlockedAsync_WhenEventAggregatorThrows_DoesNotThrow()
    {
        var (service, eventAggregator, userService) = CreateService();
        var contentKey = Guid.NewGuid();
        var userKey = Guid.NewGuid();

        userService.GetAsync(userKey).Returns((IUser?)null);
        eventAggregator
            .PublishAsync(Arg.Any<ContentUnlockedNotification>(), Arg.Any<CancellationToken>())
            .ThrowsForAnyArgs(new InvalidOperationException("Handler boom"));

        var act = async () => await service.PublishContentUnlockedAsync(contentKey, userKey);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Lock_WhenUnlocked_InsertsTheLock()
    {
        await CreateLockingService().LockContentAsync(Content, Editor);

        _database.Rows().Should().ContainSingle(row => row.ContentKey == Content && row.UserKey == Editor);
    }

    [Fact]
    public async Task Lock_WhenAnotherUserHoldsTheLock_ThrowsAlreadyLockedWithoutOverwritingAuditingOrPublishing()
    {
        _database.Insert(new ContentLocks { ContentKey = Content, UserKey = Holder, LockedAtDate = DateTime.UtcNow });

        var act = () => CreateLockingService().LockContentAsync(Content, Editor);

        await act.Should().ThrowAsync<ContentAlreadyLockedException>();
        _database.Rows().Should().ContainSingle(row => row.UserKey == Holder);
        _audit.ReceivedCalls().Should().BeEmpty();
        await _events.DidNotReceive().PublishAsync(Arg.Any<ContentLockedNotification>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Lock_ConcurrentLocksOnOneNode_ExactlyOneWins()
    {
        var service = CreateLockingService();
        var users = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();

        var won = await Task.WhenAll(users.Select(user => Task.Run(async () =>
        {
            try
            {
                await service.LockContentAsync(Content, user);
                return true;
            }
            catch (ContentAlreadyLockedException)
            {
                return false;
            }
        })));

        won.Count(w => w).Should().Be(1);
        _database.Rows().Should().ContainSingle().Which.UserKey.Should().Be(users[Array.IndexOf(won, true)]);
    }

    [Fact]
    public async Task Lock_WhenTheUserAlreadyHoldsTheLock_RefreshesIt()
    {
        _database.Insert(new ContentLocks { ContentKey = Content, UserKey = Editor, LockedAtDate = DateTime.UtcNow.AddMinutes(-5) });

        await CreateLockingService().LockContentAsync(Content, Editor);

        _database.Rows().Should().ContainSingle(row => row.UserKey == Editor && row.LockedAtDate > DateTime.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public async Task LockingAndUnlocking_OnTheSchemaBeforeTheAutoLockMigration_Works()
    {
        using var legacy = new SqliteContentLocks(autoLockColumns: false);
        var service = CreateLockingService(legacy);

        await service.LockContentAsync(Content, Editor);
        await service.LockContentAsync(Content, Editor);

        (await service.GetLockInfoAsync(Content, Editor)).IsLocked.Should().BeTrue();
        (await service.GetLockedContentKeysAsync(new HashSet<Guid> { Content })).Should().Contain(Content);
        (await service.GetLockOverviewAsync()).Items.Should().ContainSingle(item => item.Key == Content);
        await service.UnlockContentAsync(Content, Editor);
        legacy.Rows().Should().BeEmpty();
    }

    [Fact]
    public async Task Lock_WhenKeyIsNotADocument_ThrowsNotFoundAndWritesNothing()
    {
        _entities.Get(Content, UmbracoObjectTypes.Document).Returns((IEntitySlim?)null);

        var act = () => CreateLockingService().LockContentAsync(Content, Editor);

        await act.Should().ThrowAsync<ContentNotFoundException>();
        _database.Rows().Should().BeEmpty();
    }
}
