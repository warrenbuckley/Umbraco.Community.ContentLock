using ContentLock.Models.Backoffice;

namespace ContentLock.Models
{
    /// <summary>
    /// Why <see cref="Interfaces.IContentLockService.TryUnlockContentAsync"/> did or didn't unlock a page.
    /// </summary>
    public enum UnlockContentOutcome
    {
        /// <summary>The lock was removed.</summary>
        Unlocked,

        /// <summary>The page wasn't locked; nothing was changed.</summary>
        NotLocked,

        /// <summary>
        /// Another user holds the lock and the requesting user doesn't have the Unlocker permission; nothing was changed.
        /// </summary>
        NotAllowed,
    }

    /// <summary>
    /// The result of <see cref="Interfaces.IContentLockService.TryUnlockContentAsync"/>.
    /// </summary>
    public sealed class UnlockContentResult
    {
        private UnlockContentResult(UnlockContentOutcome outcome, ContentLockStatus? existingLock)
        {
            Outcome = outcome;
            ExistingLock = existingLock;
        }

        public UnlockContentOutcome Outcome { get; }

        /// <summary>The lock as it was before the call (who held it), when the page was locked.</summary>
        public ContentLockStatus? ExistingLock { get; }

        public static UnlockContentResult Unlocked(ContentLockStatus removedLock) => new(UnlockContentOutcome.Unlocked, removedLock);

        public static UnlockContentResult NotLocked() => new(UnlockContentOutcome.NotLocked, null);

        public static UnlockContentResult NotAllowed(ContentLockStatus existingLock) => new(UnlockContentOutcome.NotAllowed, existingLock);
    }
}
