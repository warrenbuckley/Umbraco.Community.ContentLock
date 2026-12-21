using ContentLock.Services;

using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Notifications;

namespace ContentLock.Notifications;

/// <summary>
/// Stops content being deleted while someone else has locked it or a page below it, and releases the user's own locks.
/// </summary>
public class ContentDeletingNotificationHandler : INotificationAsyncHandler<ContentDeletingNotification>
{
    private readonly ContentLockEnforcer _enforcer;

    public ContentDeletingNotificationHandler(ContentLockEnforcer enforcer) => _enforcer = enforcer;

    public Task HandleAsync(ContentDeletingNotification notification, CancellationToken cancellationToken)
        => _enforcer.EnforceRemovalAsync(notification, notification.DeletedEntities, "delete");
}
