using ContentLock.Models.Backoffice;
using ContentLock.Options;

namespace ContentLock.Services;

/// <summary>
/// The outcome of checking a new lock against <see cref="ContentLockOptions.LockLimitOptions"/>.
/// </summary>
/// <param name="Allowed">Whether the new lock can go ahead.</param>
/// <param name="LocksToRelease">The user's existing locks to release first (oldest first). Empty unless the
/// behaviour is <see cref="ContentLockOptions.LockLimitBehaviour.ReleaseOldest"/>.</param>
public sealed record LockLimitDecision(bool Allowed, IReadOnlyList<ContentLockOverviewItem> LocksToRelease);

/// <summary>
/// Decides whether a user may lock another page under the configured lock limit (issue #138).
/// </summary>
public static class LockLimitPolicy
{
    private static readonly LockLimitDecision AllowWithoutReleasing = new(true, []);
    private static readonly LockLimitDecision Refuse = new(false, []);

    /// <param name="allLocks">Every current lock (from the lock overview).</param>
    /// <param name="userKey">The user asking for the lock.</param>
    /// <param name="contentKey">The page they want to lock.</param>
    /// <param name="options">The configured lock limit.</param>
    public static LockLimitDecision Evaluate(
        IEnumerable<ContentLockOverviewItem> allLocks,
        Guid userKey,
        Guid contentKey,
        ContentLockOptions.LockLimitOptions options)
    {
        var max = options.MaxLocksPerUser;
        if (max <= 0)
        {
            return AllowWithoutReleasing;
        }

        // Only this user's locks count. Re-locking a page they already hold is not a new lock.
        var heldByUser = allLocks
            .Where(x => x.CheckedOutByKey == userKey && x.Key != contentKey)
            .OrderBy(x => x.LockedAtDate)
            .ThenBy(x => x.Key)
            .ToList();

        if (heldByUser.Count < max)
        {
            return AllowWithoutReleasing;
        }

        if (options.WhenLimitReached != ContentLockOptions.LockLimitBehaviour.ReleaseOldest)
        {
            return Refuse;
        }

        // Release enough of the oldest locks to leave room for the new one.
        // More than one is released only when the limit was lowered while the user held locks.
        var releaseCount = heldByUser.Count - max + 1;
        return new LockLimitDecision(true, heldByUser.Take(releaseCount).ToList());
    }
}
