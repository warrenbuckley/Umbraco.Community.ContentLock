using ContentLock.Models;
using ContentLock.Models.Database;
using ContentLock.Notifications;
using ContentLock.Services;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Umbraco.Cms.Core.Services;
using Xunit;

namespace ContentLock.Tests.Services;

/// <summary>
/// Unit tests for <see cref="ContentLockService.TryUnlockContentAsync"/> and
/// <see cref="ContentLockService.TryBulkUnlockAsync"/> (issue #165): the unlock rules live in the service,
/// pages that aren't locked are left alone, and bulk unlock is all or nothing.
/// The database is faked at the scope level (see <see cref="ContentLockServiceFixture"/>).
/// </summary>
public class ContentLockServiceTryUnlockTests
{
    private static readonly Guid Alice = Guid.NewGuid();
    private static readonly Guid Bob = Guid.NewGuid();

    private static int AuditEntries(ContentLockServiceFixture f) =>
        f.Audit.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IAuditService.AddAsync));

    private static Task DeletedLock(ContentLockServiceFixture f, Guid contentKey) =>
        f.Database.Received(1).DeleteAsync(Arg.Is<object>(o => ((ContentLocks)o).ContentKey == contentKey));

    // ──────────────────────────────────────────────────────────────────────────
    // TryUnlockContentAsync
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Unlock_YourOwnLock_UnlocksAuditsAndNotifies()
    {
        var f = ContentLockServiceFixture.Create();
        var page = Guid.NewGuid();
        f.HasLock(page, Alice);

        var result = await f.Service.TryUnlockContentAsync(page, Alice);

        result.Outcome.Should().Be(UnlockContentOutcome.Unlocked);
        result.ExistingLock!.LockedByKey.Should().Be(Alice);
        await DeletedLock(f, page);
        AuditEntries(f).Should().Be(1);
        await f.Events.Received(1).PublishAsync(Arg.Is<ContentUnlockedNotification>(n => n.ContentKey == page), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Unlock_PageThatIsNotLocked_ChangesNothing()
    {
        var f = ContentLockServiceFixture.Create();
        f.Unlockers.Add(Alice);

        var result = await f.Service.TryUnlockContentAsync(Guid.NewGuid(), Alice);

        result.Outcome.Should().Be(UnlockContentOutcome.NotLocked);
        await f.Database.DidNotReceive().DeleteAsync(Arg.Any<object>());
        AuditEntries(f).Should().Be(0);
        await f.Events.DidNotReceiveWithAnyArgs().PublishAsync(default(ContentUnlockedNotification)!, default);
    }

    [Fact]
    public async Task Unlock_SomeoneElsesLock_WithoutUnlockerPermission_IsNotAllowed()
    {
        var f = ContentLockServiceFixture.Create();
        var page = Guid.NewGuid();
        f.HasLock(page, Bob);

        var result = await f.Service.TryUnlockContentAsync(page, Alice);

        result.Outcome.Should().Be(UnlockContentOutcome.NotAllowed);
        result.ExistingLock!.LockedByKey.Should().Be(Bob);
        await f.Database.DidNotReceive().DeleteAsync(Arg.Any<object>());
        AuditEntries(f).Should().Be(0);
    }

    [Fact]
    public async Task Unlock_SomeoneElsesLock_WithUnlockerPermission_Unlocks()
    {
        var f = ContentLockServiceFixture.Create();
        var page = Guid.NewGuid();
        f.HasLock(page, Bob);
        f.Unlockers.Add(Alice);

        var result = await f.Service.TryUnlockContentAsync(page, Alice);

        result.Outcome.Should().Be(UnlockContentOutcome.Unlocked);
        await DeletedLock(f, page);
    }

    [Fact]
    public async Task Unlock_SomeoneElsesLock_WhenTheUserCannotBeFound_IsNotAllowed()
    {
        // The permission check fails closed
        var f = ContentLockServiceFixture.Create();
        var page = Guid.NewGuid();
        f.HasLock(page, Bob);
        f.MissingUsers.Add(Alice);

        var result = await f.Service.TryUnlockContentAsync(page, Alice);

        result.Outcome.Should().Be(UnlockContentOutcome.NotAllowed);
        await f.Database.DidNotReceive().DeleteAsync(Arg.Any<object>());
    }

    // ──────────────────────────────────────────────────────────────────────────
    // TryBulkUnlockAsync
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task BulkUnlock_WithoutUnlockerPermission_IsNotAllowed()
    {
        var f = ContentLockServiceFixture.Create();
        var page = Guid.NewGuid();
        f.HasLock(page, Alice);

        var result = await f.Service.TryBulkUnlockAsync([page], Alice);

        result.Outcome.Should().Be(BulkUnlockOutcome.NotAllowed);
        result.UnlockedKeys.Should().BeEmpty();
        await f.Database.DidNotReceive().DeleteAsync(Arg.Any<object>());
        f.OuterScope.DidNotReceive().Complete();
    }

    [Fact]
    public async Task BulkUnlock_WhenTheUserCannotBeFound_IsNotAllowed()
    {
        var f = ContentLockServiceFixture.Create();
        var page = Guid.NewGuid();
        f.HasLock(page, Bob);
        f.MissingUsers.Add(Alice);

        var result = await f.Service.TryBulkUnlockAsync([page], Alice);

        result.Outcome.Should().Be(BulkUnlockOutcome.NotAllowed);
        await f.Database.DidNotReceive().DeleteAsync(Arg.Any<object>());
    }

    [Fact]
    public async Task BulkUnlock_UnlocksLockedPagesInOneCommittedScope_AndSkipsPagesThatAreNotLocked()
    {
        var f = ContentLockServiceFixture.Create();
        f.Unlockers.Add(Alice);
        var alicesPage = Guid.NewGuid();
        var bobsPage = Guid.NewGuid();
        var notLocked = Guid.NewGuid();
        f.HasLock(alicesPage, Alice);
        f.HasLock(bobsPage, Bob);

        var result = await f.Service.TryBulkUnlockAsync([alicesPage, notLocked, bobsPage, bobsPage], Alice);

        result.Outcome.Should().Be(BulkUnlockOutcome.Unlocked);
        result.UnlockedKeys.Should().Equal(alicesPage, bobsPage);
        await DeletedLock(f, alicesPage);
        await DeletedLock(f, bobsPage);
        await f.Database.Received(2).DeleteAsync(Arg.Any<object>());
        AuditEntries(f).Should().Be(2);

        // Notifications only for pages that were unlocked, and only after the scope has committed
        Received.InOrder(() =>
        {
            f.OuterScope.Complete();
            f.Events.PublishAsync(Arg.Is<ContentUnlockedNotification>(n => n.ContentKey == alicesPage), Arg.Any<CancellationToken>());
            f.Events.PublishAsync(Arg.Is<ContentUnlockedNotification>(n => n.ContentKey == bobsPage), Arg.Any<CancellationToken>());
        });
        await f.Events.DidNotReceive().PublishAsync(Arg.Is<ContentUnlockedNotification>(n => n.ContentKey == notLocked), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BulkUnlock_WhenOneUnlockFails_NothingIsCommittedAndNoNotificationsAreSent()
    {
        var f = ContentLockServiceFixture.Create();
        f.Unlockers.Add(Alice);
        var first = Guid.NewGuid();
        var failing = Guid.NewGuid();
        f.HasLock(first, Bob);
        f.HasLock(failing, Bob);
        f.Database.DeleteAsync(Arg.Is<object>(o => ((ContentLocks)o).ContentKey == failing))
            .ThrowsAsync(new InvalidOperationException("database error"));

        var act = () => f.Service.TryBulkUnlockAsync([first, failing], Alice);

        await act.Should().ThrowAsync<ContentLock.Exceptions.ContentLockException>();
        f.OuterScope.DidNotReceive().Complete(); // the first unlock is rolled back with it
        await f.Events.DidNotReceiveWithAnyArgs().PublishAsync(default(ContentUnlockedNotification)!, default);
    }
}
