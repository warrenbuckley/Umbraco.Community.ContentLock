namespace ContentLock.Models
{
    /// <summary>
    /// Why <see cref="Interfaces.IContentLockService.TryBulkUnlockAsync"/> did or didn't unlock pages.
    /// </summary>
    public enum BulkUnlockOutcome
    {
        /// <summary>
        /// Every requested page that was locked has been unlocked. <see cref="BulkUnlockResult.UnlockedKeys"/> lists them;
        /// requested pages that weren't locked are skipped.
        /// </summary>
        Unlocked,

        /// <summary>The requesting user doesn't have the Unlocker permission; nothing was changed.</summary>
        NotAllowed,
    }

    /// <summary>
    /// The result of <see cref="Interfaces.IContentLockService.TryBulkUnlockAsync"/>.
    /// </summary>
    public sealed class BulkUnlockResult
    {
        private BulkUnlockResult(BulkUnlockOutcome outcome, IReadOnlyList<Guid> unlockedKeys)
        {
            Outcome = outcome;
            UnlockedKeys = unlockedKeys;
        }

        public BulkUnlockOutcome Outcome { get; }

        /// <summary>The pages that were actually unlocked.</summary>
        public IReadOnlyList<Guid> UnlockedKeys { get; }

        public static BulkUnlockResult Unlocked(IReadOnlyList<Guid> unlockedKeys) => new(BulkUnlockOutcome.Unlocked, unlockedKeys);

        public static BulkUnlockResult NotAllowed() => new(BulkUnlockOutcome.NotAllowed, []);
    }
}
