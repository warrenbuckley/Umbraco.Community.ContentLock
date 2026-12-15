using ContentLock.Models.Backoffice;
using ContentLock.Options;
using ContentLock.Services;
using FluentAssertions;
using Xunit;

using static ContentLock.Options.ContentLockOptions;

namespace ContentLock.Tests.Services;

/// <summary>
/// Unit tests for <see cref="LockLimitPolicy"/> (issue #138).
/// </summary>
public class LockLimitPolicyTests
{
    private static readonly Guid Alice = Guid.NewGuid();
    private static readonly Guid Bob = Guid.NewGuid();
    private static readonly DateTime Start = new(2026, 12, 15, 9, 0, 0);

    private static ContentLockOverviewItem Lock(Guid user, int minutesAfterStart, Guid? key = null) => new()
    {
        Key = key ?? Guid.NewGuid(),
        NodeName = $"Page {minutesAfterStart}",
        ContentType = "page",
        CheckedOutBy = user == Alice ? "Alice" : "Bob",
        CheckedOutByKey = user,
        LockedAtDate = Start.AddMinutes(minutesAfterStart),
    };

    private static LockLimitOptions Limit(int max, LockLimitBehaviour behaviour = LockLimitBehaviour.Reject) =>
        new() { MaxLocksPerUser = max, WhenLimitReached = behaviour };

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NoLimitConfigured_AlwaysAllows(int max)
    {
        var locks = Enumerable.Range(0, 10).Select(i => Lock(Alice, i)).ToList();

        var decision = LockLimitPolicy.Evaluate(locks, Alice, Guid.NewGuid(), Limit(max));

        decision.Allowed.Should().BeTrue();
        decision.LocksToRelease.Should().BeEmpty();
    }

    [Fact]
    public void UnderTheLimit_Allows()
    {
        var locks = new[] { Lock(Alice, 0) };

        var decision = LockLimitPolicy.Evaluate(locks, Alice, Guid.NewGuid(), Limit(2));

        decision.Allowed.Should().BeTrue();
        decision.LocksToRelease.Should().BeEmpty();
    }

    [Fact]
    public void AtTheLimit_Reject_RefusesTheNewLock()
    {
        var locks = new[] { Lock(Alice, 0), Lock(Alice, 1) };

        var decision = LockLimitPolicy.Evaluate(locks, Alice, Guid.NewGuid(), Limit(2));

        decision.Allowed.Should().BeFalse();
        decision.LocksToRelease.Should().BeEmpty();
    }

    [Fact]
    public void AtTheLimit_ReleaseOldest_ReleasesTheUsersOldestLock()
    {
        var newest = Lock(Alice, 5);
        var oldest = Lock(Alice, 1);
        var locks = new[] { newest, oldest };

        var decision = LockLimitPolicy.Evaluate(locks, Alice, Guid.NewGuid(), Limit(2, LockLimitBehaviour.ReleaseOldest));

        decision.Allowed.Should().BeTrue();
        decision.LocksToRelease.Should().ContainSingle().Which.Key.Should().Be(oldest.Key);
    }

    [Fact]
    public void OtherUsersLocks_DoNotCount()
    {
        var locks = new[] { Lock(Bob, 0), Lock(Bob, 1), Lock(Bob, 2), Lock(Alice, 3) };

        var decision = LockLimitPolicy.Evaluate(locks, Alice, Guid.NewGuid(), Limit(2, LockLimitBehaviour.ReleaseOldest));

        decision.Allowed.Should().BeTrue();
        decision.LocksToRelease.Should().BeEmpty("Alice only holds one lock, and Bob's locks must never be released");
    }

    [Fact]
    public void RelockingAPageYouAlreadyHold_IsNotANewLock()
    {
        var page = Guid.NewGuid();
        var locks = new[] { Lock(Alice, 0, page), Lock(Alice, 1) };

        var decision = LockLimitPolicy.Evaluate(locks, Alice, page, Limit(2));

        decision.Allowed.Should().BeTrue();
        decision.LocksToRelease.Should().BeEmpty();
    }

    [Fact]
    public void LimitLoweredAtRuntime_Reject_StillRefuses()
    {
        var locks = new[] { Lock(Alice, 0), Lock(Alice, 1), Lock(Alice, 2) };

        var decision = LockLimitPolicy.Evaluate(locks, Alice, Guid.NewGuid(), Limit(1));

        decision.Allowed.Should().BeFalse();
    }

    [Fact]
    public void LimitLoweredAtRuntime_ReleaseOldest_ReleasesEnoughToMakeRoom()
    {
        // Alice holds 3 locks but the limit is now 1, so all 3 must go to make room for the new one
        var locks = new[] { Lock(Alice, 2), Lock(Alice, 0), Lock(Alice, 1) };

        var decision = LockLimitPolicy.Evaluate(locks, Alice, Guid.NewGuid(), Limit(1, LockLimitBehaviour.ReleaseOldest));

        decision.Allowed.Should().BeTrue();
        decision.LocksToRelease.Select(l => l.LockedAtDate)
            .Should().Equal(Start.AddMinutes(0), Start.AddMinutes(1), Start.AddMinutes(2));
    }

    [Fact]
    public void LimitLoweredAtRuntime_ReleaseOldest_KeepsTheNewestLocksThatStillFit()
    {
        var locks = new[] { Lock(Alice, 0), Lock(Alice, 1), Lock(Alice, 2), Lock(Alice, 3) };

        var decision = LockLimitPolicy.Evaluate(locks, Alice, Guid.NewGuid(), Limit(2, LockLimitBehaviour.ReleaseOldest));

        // 4 held, room for 1 more under a limit of 2 means releasing the 3 oldest
        decision.LocksToRelease.Select(l => l.LockedAtDate)
            .Should().Equal(Start.AddMinutes(0), Start.AddMinutes(1), Start.AddMinutes(2));
    }
}
