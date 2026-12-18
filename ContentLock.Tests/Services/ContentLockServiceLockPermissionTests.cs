using ContentLock.Models;
using ContentLock.Models.Database;
using ContentLock.Notifications;
using ContentLock.Options;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace ContentLock.Tests.Services;

/// <summary>
/// The <c>ContentLock.Lock</c> permission (issue #48):
/// <list type="bullet">
/// <item>It only controls taking a lock.</item>
/// <item>Anyone can always release their own lock, so nobody is left stuck when the permission is removed.</item>
/// <item>It is separate from Unlocker: a user can have Unlocker without Lock (for example a team lead who
/// doesn't edit pages but clears other people's locks).</item>
/// </list>
/// </summary>
public class ContentLockServiceLockPermissionTests
{
    private static readonly Guid Alice = Guid.NewGuid();
    private static readonly Guid Bob = Guid.NewGuid();

    [Fact]
    public async Task Lock_WithoutLockPermission_IsNotAllowedAndChangesNothing()
    {
        var f = ContentLockServiceFixture.Create();
        f.CannotLock.Add(Alice);
        var page = Guid.NewGuid();

        var result = await f.Service.TryLockContentAsync(page, Alice);

        result.Outcome.Should().Be(LockContentOutcome.NotAllowed);
        result.Lock.Should().BeNull();
        await f.Database.DidNotReceive().SaveAsync(Arg.Any<ContentLocks>());
        f.OuterScope.DidNotReceive().Complete();
        await f.Events.DidNotReceiveWithAnyArgs().PublishAsync(default(ContentLockedNotification)!, default);
    }

    [Fact]
    public async Task Lock_WithoutLockPermission_IsNotAllowed_EvenWithUnlockerPermission()
    {
        var f = ContentLockServiceFixture.Create();
        f.CannotLock.Add(Alice);
        f.Unlockers.Add(Alice);

        var result = await f.Service.TryLockContentAsync(Guid.NewGuid(), Alice);

        result.Outcome.Should().Be(LockContentOutcome.NotAllowed);
    }

    [Fact]
    public async Task Lock_WithoutLockPermission_DoesNotReleaseOldLocks()
    {
        var f = ContentLockServiceFixture.Create(maxLocksPerUser: 1,
            whenLimitReached: ContentLockOptions.LockLimitBehaviour.ReleaseOldest);
        f.CannotLock.Add(Alice);
        f.HasLock(Guid.NewGuid(), Alice);

        var result = await f.Service.TryLockContentAsync(Guid.NewGuid(), Alice);

        result.Outcome.Should().Be(LockContentOutcome.NotAllowed);
        await f.Database.DidNotReceive().DeleteAsync(Arg.Any<object>());
    }

    [Fact]
    public async Task Lock_WhenTheUserCantBeFound_IsNotAllowed()
    {
        var f = ContentLockServiceFixture.Create();
        f.MissingUsers.Add(Alice);

        var result = await f.Service.TryLockContentAsync(Guid.NewGuid(), Alice);

        result.Outcome.Should().Be(LockContentOutcome.NotAllowed);
    }

    [Fact]
    public async Task Unlock_YourOwnLock_WithoutLockPermission_StillUnlocks()
    {
        // The permission was removed after the user locked the page: they can still release it
        var f = ContentLockServiceFixture.Create();
        f.CannotLock.Add(Alice);
        var page = Guid.NewGuid();
        f.HasLock(page, Alice);

        var result = await f.Service.TryUnlockContentAsync(page, Alice);

        result.Outcome.Should().Be(UnlockContentOutcome.Unlocked);
        await f.Database.Received(1).DeleteAsync(Arg.Is<object>(o => ((ContentLocks)o).ContentKey == page));
    }

    [Fact]
    public async Task Unlock_SomeoneElsesLock_WithUnlockerButNoLockPermission_Unlocks()
    {
        var f = ContentLockServiceFixture.Create();
        f.CannotLock.Add(Alice);
        f.Unlockers.Add(Alice);
        var page = Guid.NewGuid();
        f.HasLock(page, Bob);

        var result = await f.Service.TryUnlockContentAsync(page, Alice);

        result.Outcome.Should().Be(UnlockContentOutcome.Unlocked);
    }

    [Fact]
    public async Task BulkUnlock_WithUnlockerButNoLockPermission_Unlocks()
    {
        var f = ContentLockServiceFixture.Create();
        f.CannotLock.Add(Alice);
        f.Unlockers.Add(Alice);
        var page = Guid.NewGuid();
        f.HasLock(page, Bob);

        var result = await f.Service.TryBulkUnlockAsync([page], Alice);

        result.Outcome.Should().Be(BulkUnlockOutcome.Unlocked);
        result.UnlockedKeys.Should().Equal(page);
    }
}
