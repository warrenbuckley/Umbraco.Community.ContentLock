using ContentLock.Models;
using ContentLock.Models.Backoffice;

namespace ContentLock.Interfaces
{
    public interface IContentLockService
    {
        /// <summary>
        /// Locks a content node for a user, applying all of ContentLock's rules. Use this to lock on behalf of a user.
        /// </summary>
        /// <remarks>
        /// <list type="bullet">
        /// <item>Refuses when the user doesn't have the Lock permission (<see cref="Constants.LockPermission"/>).</item>
        /// <item>Refuses when another user already holds the lock.</item>
        /// <item>Applies <c>ContentLock:LockLimit</c>: refuses at the limit (<c>Reject</c>), or releases the user's
        /// oldest locks first (<c>ReleaseOldest</c>).</item>
        /// </list>
        /// Released locks and the new lock are written in one database scope, so either all of it happens or none of it.
        /// Notifications are published only after the changes are saved.
        /// </remarks>
        /// <param name="contentKey">The content node key to lock</param>
        /// <param name="userKey">The user key, requesting to lock the node</param>
        Task<LockContentResult> TryLockContentAsync(Guid contentKey, Guid userKey);

        /// <summary>
        /// Lock a content node with a given user, without checking who holds the lock or the lock limit.
        /// Prefer <see cref="TryLockContentAsync"/>, which applies those rules.
        /// </summary>
        /// <param name="contentKey">The content node key to lock</param>
        /// <param name="userKey">The user key, requesting to lock the node</param>
        Task<ContentLockOverviewItem> LockContentAsync(Guid contentKey, Guid userKey);

        /// <summary>
        /// Unlocks a content node for a user, applying ContentLock's rules. Use this to unlock on behalf of a user.
        /// </summary>
        /// <remarks>
        /// <list type="bullet">
        /// <item>Does nothing (no audit entry or notification) when the page isn't locked.</item>
        /// <item>Only the user holding the lock, or a user with the Unlocker permission, can unlock it.
        /// Releasing your own lock never needs the Lock permission.</item>
        /// </list>
        /// </remarks>
        /// <param name="contentKey">The content node key to unlock</param>
        /// <param name="userKey">The user key, requesting to unlock the node</param>
        Task<UnlockContentResult> TryUnlockContentAsync(Guid contentKey, Guid userKey);

        /// <summary>
        /// Unlocks several content nodes at once, for a user with the Unlocker permission.
        /// </summary>
        /// <remarks>
        /// Pages that aren't locked are skipped. All unlocks are saved in one database scope, so either all of them
        /// happen or none do. Notifications are published only after the changes are saved.
        /// </remarks>
        /// <param name="contentKeys">The content node keys to unlock</param>
        /// <param name="userKey">The user key, requesting the bulk unlock</param>
        Task<BulkUnlockResult> TryBulkUnlockAsync(IEnumerable<Guid> contentKeys, Guid userKey);

        /// <summary>
        /// Unlock a content node, without checking whether it is locked or who holds the lock.
        /// Prefer <see cref="TryUnlockContentAsync"/>, which applies those rules.
        /// </summary>
        /// <param name="contentKey"></param>
        /// <param name="userKey"></param>
        Task UnlockContentAsync(Guid contentKey, Guid userKey);

        /// <summary>
        /// Gets a status of a lock
        /// </summary>
        /// <param name="contentKey"></param>
        /// <param name="userKey"></param>
        /// <returns></returns>
        Task<ContentLockStatus> GetLockInfoAsync(Guid contentKey, Guid userKey);

        /// <summary>
        /// This is an overview of all content locks in place
        /// Used for the overview dashboard
        /// </summary>
        Task<ContentLockOverview> GetLockOverviewAsync();

        /// <summary>
        /// Gets the locks on the given pages, with who holds them. Pages that aren't locked are left out.
        /// </summary>
        /// <param name="contentKeys">The content node keys to check</param>
        /// <param name="includeDescendants">Whether to include locks on pages anywhere below the given pages</param>
        Task<IReadOnlyList<ContentLockOverviewItem>> GetLocksAsync(IReadOnlySet<Guid> contentKeys, bool includeDescendants = false);

        /// <summary>
        /// Returns the subset of the provided content keys that are currently locked.
        /// Used in conjunction with FlagProvider to determine which content nodes are locked.
        /// </summary>
        /// <param name="keys">A set of content node keys to check for lock status.</param>
        /// <returns>
        /// Only the returned list of keys are locked.
        /// </returns>
        Task<IReadOnlySet<Guid>> GetLockedContentKeysAsync(IReadOnlySet<Guid> keys);
    }
}
