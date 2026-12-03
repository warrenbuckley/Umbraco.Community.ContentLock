namespace ContentLock.AutoLock;

public interface IAutoLockService
{
    Task<bool> AcquireAsync(Guid contentKey, Guid userKey, string? connectionId);

    Task<bool> HeartbeatAsync(Guid contentKey, Guid userKey, string? connectionId);

    Task<bool> ReleaseAsync(Guid contentKey, Guid userKey);

    Task ReleaseConnectionAsync(string connectionId);

    Task<int> ReleaseInactiveAsync(TimeSpan inactivity);
}
