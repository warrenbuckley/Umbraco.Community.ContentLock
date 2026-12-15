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
        /// Unlock a content node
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
