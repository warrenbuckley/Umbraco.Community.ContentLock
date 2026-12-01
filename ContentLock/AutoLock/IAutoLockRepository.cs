namespace ContentLock.AutoLock;

public sealed record AutoLockHolder(Guid ContentKey, Guid UserKey);

public interface IAutoLockRepository
{
    Task<bool> HasAutoLockColumnsAsync();

    void RecheckAutoLockColumns();

    Task<bool> TryInsertAutoLockAsync(Guid contentKey, Guid userKey, string? connectionId, DateTime utcNow);

    Task MarkAutoLockAsync(Guid contentKey, Guid userKey, string? connectionId, DateTime utcNow);

    /// <returns>True when the user still holds the auto-lock.</returns>
    Task<bool> TouchAsync(Guid contentKey, Guid userKey, string? connectionId, DateTime utcNow);

    /// <summary>Atomically turns the auto-lock into a plain lock; only the caller that succeeds may unlock it.</summary>
    Task<bool> TryClaimReleaseAsync(Guid contentKey, Guid userKey);

    Task ClearAutoLockAsync(Guid contentKey, Guid userKey);

    Task<IReadOnlyList<AutoLockHolder>> GetByConnectionAsync(string connectionId);

    Task<IReadOnlyList<AutoLockHolder>> GetInactiveAsync(DateTime cutoffUtc);
}
