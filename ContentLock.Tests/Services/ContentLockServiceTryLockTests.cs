using System.Data;
using ContentLock.Exceptions;
using ContentLock.Models;
using ContentLock.Models.Database;
using ContentLock.Notifications;
using ContentLock.Options;
using ContentLock.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Scoping;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Infrastructure.Scoping;
using Xunit;
using IScope = Umbraco.Cms.Infrastructure.Scoping.IScope;
using IScopeProvider = Umbraco.Cms.Infrastructure.Scoping.IScopeProvider;

namespace ContentLock.Tests.Services;

/// <summary>
/// Unit tests for <see cref="ContentLockService.TryLockContentAsync"/>: the lock rules
/// (already locked by someone else, <c>ContentLock:LockLimit</c>) and that releasing + locking
/// is committed in one outer scope, with notifications published only after it commits.
/// The database is faked at the <see cref="IScopeProvider"/> level.
/// </summary>
public class ContentLockServiceTryLockTests
{
    private static readonly Guid Alice = Guid.NewGuid();
    private static readonly Guid Bob = Guid.NewGuid();

    private sealed class Fixture
    {
        public required ContentLockService Service { get; init; }
        public required IUmbracoDatabase Database { get; init; }
        public required IScope OuterScope { get; init; }
        public required IEventAggregator Events { get; init; }
        public required ContentLockOptions Options { get; init; }

        public void HasLock(Guid contentKey, Guid userKey, int minutesAgo = 1) => Rows.Add(new ContentLocks
        {
            ContentKey = contentKey,
            UserKey = userKey,
            LockedAtDate = DateTime.Now.AddMinutes(-minutesAgo),
        });

        public required List<ContentLocks> Rows { get; init; }

        /// <summary>Content keys that don't exist (deleted pages).</summary>
        public required HashSet<Guid> MissingPages { get; init; }
    }

    private static Fixture CreateFixture(int maxLocksPerUser = 0,
        ContentLockOptions.LockLimitBehaviour whenLimitReached = ContentLockOptions.LockLimitBehaviour.Reject)
    {
        var rows = new List<ContentLocks>();

        var database = Substitute.For<IUmbracoDatabase>();
        database.SingleOrDefaultById<ContentLocks>(Arg.Any<object>())
            .Returns(ci => rows.SingleOrDefault(r => r.ContentKey == (Guid)ci[0]));
        database.Fetch<ContentLocks>().Returns(_ => rows.ToList());

        // Inner scopes (the existing lock/unlock/read methods) auto-complete; the outer scope
        // created by TryLockContentAsync must be completed explicitly, only on success.
        var innerScope = Substitute.For<IScope>();
        innerScope.Database.Returns(database);
        var outerScope = Substitute.For<IScope>();
        outerScope.Database.Returns(database);

        var scopeProvider = Substitute.For<IScopeProvider>();
        scopeProvider.CreateScope(Arg.Any<IsolationLevel>(), Arg.Any<RepositoryCacheMode>(), Arg.Any<IEventDispatcher?>(),
                Arg.Any<IScopedNotificationPublisher?>(), Arg.Any<bool?>(), Arg.Any<bool>(), true)
            .Returns(innerScope);
        scopeProvider.CreateScope(Arg.Any<IsolationLevel>(), Arg.Any<RepositoryCacheMode>(), Arg.Any<IEventDispatcher?>(),
                Arg.Any<IScopedNotificationPublisher?>(), Arg.Any<bool?>(), Arg.Any<bool>(), false)
            .Returns(outerScope);

        // Every content key is a real page, named after its key, unless it's in missingPages
        var missingPages = new HashSet<Guid>();
        var entities = Substitute.For<IEntityService>();
        entities.Get(Arg.Any<Guid>(), UmbracoObjectTypes.Document).Returns(ci =>
        {
            if (missingPages.Contains((Guid)ci[0])) return null;

            var page = Substitute.For<IDocumentEntitySlim>();
            page.Name.Returns(ci[0].ToString());
            page.ContentTypeAlias.Returns("page");
            return page;
        });

        var options = new ContentLockOptions
        {
            LockLimit = new() { MaxLocksPerUser = maxLocksPerUser, WhenLimitReached = whenLimitReached },
        };
        var optionsMonitor = Substitute.For<IOptionsMonitor<ContentLockOptions>>();
        optionsMonitor.CurrentValue.Returns(_ => options);

        var events = Substitute.For<IEventAggregator>();

        var service = new ContentLockService(
            NullLogger<ContentLockService>.Instance,
            scopeProvider,
            Substitute.For<IUserService>(),
            Substitute.For<IAuditService>(),
            Substitute.For<IUserIdKeyResolver>(),
            Substitute.For<IIdKeyMap>(),
            entities,
            events,
            optionsMonitor);

        return new Fixture
        {
            Service = service,
            Database = database,
            OuterScope = outerScope,
            Events = events,
            Options = options,
            Rows = rows, // the list the fake database reads from
            MissingPages = missingPages,
        };
    }

    private static Task SavedLock(IUmbracoDatabase db, Guid contentKey) =>
        db.Received(1).SaveAsync(Arg.Is<ContentLocks>(l => l.ContentKey == contentKey));

    [Fact]
    public async Task NotLocked_NoLimit_LocksCommitsAndDoesNotReadAllLocks()
    {
        var f = CreateFixture();
        var page = Guid.NewGuid();

        var result = await f.Service.TryLockContentAsync(page, Alice);

        result.Outcome.Should().Be(LockContentOutcome.Locked);
        result.Lock!.Key.Should().Be(page);
        result.Lock.CheckedOutByKey.Should().Be(Alice);
        result.ReleasedLocks.Should().BeEmpty();
        await SavedLock(f.Database, page);
        f.OuterScope.Received(1).Complete();
        f.Database.DidNotReceive().Fetch<ContentLocks>();
        await f.Events.Received(1).PublishAsync(Arg.Is<ContentLockedNotification>(n => n.LockItem.Key == page), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LockedByAnotherUser_RefusesAndChangesNothing()
    {
        var f = CreateFixture();
        var page = Guid.NewGuid();
        f.HasLock(page, Bob);

        var result = await f.Service.TryLockContentAsync(page, Alice);

        result.Outcome.Should().Be(LockContentOutcome.AlreadyLockedByAnotherUser);
        result.ExistingLock!.LockedByKey.Should().Be(Bob);
        await f.Database.DidNotReceive().SaveAsync(Arg.Any<ContentLocks>());
        f.OuterScope.DidNotReceive().Complete();
        await f.Events.DidNotReceiveWithAnyArgs().PublishAsync(default(ContentLockedNotification)!, default);
    }

    [Fact]
    public async Task AlreadyLockedBySelf_LocksAgain()
    {
        var f = CreateFixture();
        var page = Guid.NewGuid();
        f.HasLock(page, Alice);

        var result = await f.Service.TryLockContentAsync(page, Alice);

        result.Outcome.Should().Be(LockContentOutcome.Locked);
        await SavedLock(f.Database, page);
    }

    [Fact]
    public async Task AtLimit_Reject_RefusesAndChangesNothing()
    {
        var f = CreateFixture(maxLocksPerUser: 2);
        f.HasLock(Guid.NewGuid(), Alice, minutesAgo: 10);
        f.HasLock(Guid.NewGuid(), Alice, minutesAgo: 5);
        var page = Guid.NewGuid();

        var result = await f.Service.TryLockContentAsync(page, Alice);

        result.Outcome.Should().Be(LockContentOutcome.LockLimitReached);
        result.MaxLocksPerUser.Should().Be(2);
        await f.Database.DidNotReceive().SaveAsync(Arg.Any<ContentLocks>());
        await f.Database.DidNotReceive().DeleteAsync(Arg.Any<object>());
        f.OuterScope.DidNotReceive().Complete();
    }

    [Fact]
    public async Task AtLimit_ReleaseOldest_ReleasesOldestThenLocksInOneCommittedScope()
    {
        var f = CreateFixture(maxLocksPerUser: 2, whenLimitReached: ContentLockOptions.LockLimitBehaviour.ReleaseOldest);
        var oldest = Guid.NewGuid();
        var newer = Guid.NewGuid();
        f.HasLock(newer, Alice, minutesAgo: 5);
        f.HasLock(oldest, Alice, minutesAgo: 10);
        f.HasLock(Guid.NewGuid(), Bob, minutesAgo: 60); // other users' locks never count or get released
        var page = Guid.NewGuid();

        var result = await f.Service.TryLockContentAsync(page, Alice);

        result.Outcome.Should().Be(LockContentOutcome.Locked);
        result.ReleasedLocks.Select(l => l.Key).Should().Equal(oldest);
        await f.Database.Received(1).DeleteAsync(Arg.Is<object>(o => ((ContentLocks)o).ContentKey == oldest));
        await f.Database.Received(1).DeleteAsync(Arg.Any<object>());
        await SavedLock(f.Database, page);

        // Notifications go out only after the outer scope has committed
        Received.InOrder(() =>
        {
            f.OuterScope.Complete();
            f.Events.PublishAsync(Arg.Is<ContentUnlockedNotification>(n => n.ContentKey == oldest), Arg.Any<CancellationToken>());
            f.Events.PublishAsync(Arg.Is<ContentLockedNotification>(n => n.LockItem.Key == page), Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task AtLimit_RelockingAPageYouHold_IsNotANewLock()
    {
        var f = CreateFixture(maxLocksPerUser: 1);
        var page = Guid.NewGuid();
        f.HasLock(page, Alice);

        var result = await f.Service.TryLockContentAsync(page, Alice);

        result.Outcome.Should().Be(LockContentOutcome.Locked);
    }

    [Fact]
    public async Task ReleaseOldest_WhenTheNewLockFails_NothingIsCommittedAndNoNotificationsAreSent()
    {
        var f = CreateFixture(maxLocksPerUser: 1, whenLimitReached: ContentLockOptions.LockLimitBehaviour.ReleaseOldest);
        f.HasLock(Guid.NewGuid(), Alice, minutesAgo: 10);
        var missingPage = Guid.NewGuid();
        f.MissingPages.Add(missingPage);

        var act = () => f.Service.TryLockContentAsync(missingPage, Alice);

        await act.Should().ThrowAsync<ContentLockException>();
        f.OuterScope.DidNotReceive().Complete(); // the released lock is rolled back with it
        await f.Events.DidNotReceiveWithAnyArgs().PublishAsync(default(ContentUnlockedNotification)!, default);
        await f.Events.DidNotReceiveWithAnyArgs().PublishAsync(default(ContentLockedNotification)!, default);
    }

    [Fact]
    public async Task ReadsTheLimitOnEveryCall_SoChangesApplyWithoutARestart()
    {
        var f = CreateFixture(maxLocksPerUser: 1);
        f.HasLock(Guid.NewGuid(), Alice);
        var page = Guid.NewGuid();

        (await f.Service.TryLockContentAsync(page, Alice)).Outcome.Should().Be(LockContentOutcome.LockLimitReached);

        f.Options.LockLimit.MaxLocksPerUser = 0;

        (await f.Service.TryLockContentAsync(page, Alice)).Outcome.Should().Be(LockContentOutcome.Locked);
    }
}
