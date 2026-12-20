namespace ContentLock
{
    public class Constants
    {
        public const string ApiName = "contentlock";

        /// <summary>
        /// The Unlocker permission: unlock pages locked by other users, and bulk unlock from the dashboard.
        /// </summary>
        public const string Permission = "ContentLock.Unlocker";

        /// <summary>
        /// The Lock permission: lock a page. It doesn't affect unlocking: anyone can always release their own lock.
        /// </summary>
        public const string LockPermission = "ContentLock.Lock";

        /// <summary>
        /// The id of ContentLock's row in Umbraco's <c>umbracoLock</c> table (added by the migration step
        /// <c>AddContentLockDistributedLock</c>). Locking and bulk unlocking take this write lock before they read,
        /// so their check and their write happen together, one request at a time (#183).
        /// Umbraco's own locks are negative, so a positive id stays clear of them. Packages have no register of ids,
        /// so this one comes from the package name, which makes a clash with another package unlikely: the first
        /// 4 bytes of SHA-256("Umbraco.Community.ContentLock"), as a big-endian int with the sign bit cleared.
        /// Never change it once released: existing sites have a row with this id.
        /// </summary>
        public const int DistributedLockId = 1_923_868_607;

        /// <summary>
        /// Values of <c>ProblemDetails.Type</c> returned by the ContentLock API, so the backoffice
        /// can show a localized message for a known error.
        /// </summary>
        public static class ProblemTypes
        {
            /// <summary>The user already holds the maximum number of locks (see <c>ContentLock:LockLimit</c>).</summary>
            public const string LockLimitReached = "ContentLock.LockLimitReached";

            /// <summary>The user doesn't have the Lock permission.</summary>
            public const string LockDenied = "ContentLock.LockDenied";

            /// <summary>Another user already holds the lock on the page. Extension: <c>lockedBy</c> (their name).</summary>
            public const string AlreadyLocked = "ContentLock.AlreadyLocked";

            /// <summary>
            /// The page is locked by another user and the requesting user doesn't have the Unlocker permission.
            /// Extension: <c>lockedBy</c> (their name).
            /// </summary>
            public const string UnlockDenied = "ContentLock.UnlockDenied";

            /// <summary>The page isn't locked, so there is nothing to unlock.</summary>
            public const string NotLocked = "ContentLock.NotLocked";

            /// <summary>Bulk unlock needs the Unlocker permission.</summary>
            public const string BulkUnlockDenied = "ContentLock.BulkUnlockDenied";
        }
    }
}
