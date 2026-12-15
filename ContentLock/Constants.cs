namespace ContentLock
{
    public class Constants
    {
        public const string ApiName = "contentlock";

        public const string Permission = "ContentLock.Unlocker";

        /// <summary>
        /// Values of <c>ProblemDetails.Type</c> returned by the ContentLock API, so the backoffice
        /// can show a localized message for a known error.
        /// </summary>
        public static class ProblemTypes
        {
            /// <summary>The user already holds the maximum number of locks (see <c>ContentLock:LockLimit</c>).</summary>
            public const string LockLimitReached = "ContentLock.LockLimitReached";
        }
    }
}
