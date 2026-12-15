namespace ContentLock.Models.Backoffice
{
    /// <summary>
    /// Response from the Lock endpoint: the new lock, plus any of the user's locks that were
    /// released to make room for it (when <c>ContentLock:LockLimit:WhenLimitReached</c> is <c>ReleaseOldest</c>).
    /// </summary>
    public class LockContentResponseModel : ContentLockOverviewItem
    {
        public IReadOnlyList<ContentLockOverviewItem> ReleasedLocks { get; set; } = [];

        public static LockContentResponseModel From(ContentLockOverviewItem lockItem, IReadOnlyList<ContentLockOverviewItem> releasedLocks) =>
            new()
            {
                Key = lockItem.Key,
                NodeName = lockItem.NodeName,
                ContentType = lockItem.ContentType,
                CheckedOutBy = lockItem.CheckedOutBy,
                CheckedOutByKey = lockItem.CheckedOutByKey,
                LastEdited = lockItem.LastEdited,
                LockedAtDate = lockItem.LockedAtDate,
                ReleasedLocks = releasedLocks,
            };
    }
}
