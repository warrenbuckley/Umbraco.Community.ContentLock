using ContentLock.Models.Backoffice;

namespace ContentLock.Models
{
    /// <summary>
    /// Why <see cref="Interfaces.IContentLockService.TryLockContentAsync"/> did or didn't lock a page.
    /// </summary>
    public enum LockContentOutcome
    {
        /// <summary>The page is now locked by the requesting user.</summary>
        Locked,

        /// <summary>Another user already holds the lock; nothing was changed.</summary>
        AlreadyLockedByAnotherUser,

        /// <summary>
        /// The user is at <c>ContentLock:LockLimit:MaxLocksPerUser</c> and <c>WhenLimitReached</c> is <c>Reject</c>;
        /// nothing was changed.
        /// </summary>
        LockLimitReached,

        /// <summary>The user doesn't have the Lock permission; nothing was changed.</summary>
        NotAllowed,
    }

    /// <summary>
    /// The result of <see cref="Interfaces.IContentLockService.TryLockContentAsync"/>.
    /// </summary>
    public sealed class LockContentResult
    {
        private LockContentResult(LockContentOutcome outcome) => Outcome = outcome;

        public LockContentOutcome Outcome { get; }

        /// <summary>The new lock, when <see cref="Outcome"/> is <see cref="LockContentOutcome.Locked"/>.</summary>
        public ContentLockOverviewItem? Lock { get; private init; }

        /// <summary>
        /// The user's own locks that were released to make room for the new one
        /// (<c>WhenLimitReached</c> = <c>ReleaseOldest</c>). Empty otherwise.
        /// </summary>
        public IReadOnlyList<ContentLockOverviewItem> ReleasedLocks { get; private init; } = [];

        /// <summary>Who holds the lock, when <see cref="Outcome"/> is <see cref="LockContentOutcome.AlreadyLockedByAnotherUser"/>.</summary>
        public ContentLockStatus? ExistingLock { get; private init; }

        /// <summary>The configured limit, when <see cref="Outcome"/> is <see cref="LockContentOutcome.LockLimitReached"/>.</summary>
        public int MaxLocksPerUser { get; private init; }

        public static LockContentResult Locked(ContentLockOverviewItem lockItem, IReadOnlyList<ContentLockOverviewItem> releasedLocks) =>
            new(LockContentOutcome.Locked) { Lock = lockItem, ReleasedLocks = releasedLocks };

        public static LockContentResult AlreadyLockedByAnotherUser(ContentLockStatus existingLock) =>
            new(LockContentOutcome.AlreadyLockedByAnotherUser) { ExistingLock = existingLock };

        public static LockContentResult NotAllowed() => new(LockContentOutcome.NotAllowed);

        public static LockContentResult LockLimitReached(int maxLocksPerUser) =>
            new(LockContentOutcome.LockLimitReached) { MaxLocksPerUser = maxLocksPerUser };
    }
}
