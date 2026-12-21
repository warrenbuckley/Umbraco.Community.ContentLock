using ContentLock.Services;

using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Notifications;

namespace ContentLock.Notifications;

/// <summary>
/// Stops content being moved to the recycle bin while someone else has locked it or a page below it, and releases the
/// user's own locks.
/// </summary>
public class ContentMovingToRecycleBinHandler : INotificationAsyncHandler<ContentMovingToRecycleBinNotification>
{
    private readonly ContentLockEnforcer _enforcer;

    public ContentMovingToRecycleBinHandler(ContentLockEnforcer enforcer) => _enforcer = enforcer;

    public Task HandleAsync(ContentMovingToRecycleBinNotification notification, CancellationToken cancellationToken)
        => _enforcer.EnforceRemovalAsync(
            notification, notification.MoveInfoCollection.Select(x => x.Entity), "move to the recycle bin");
}
