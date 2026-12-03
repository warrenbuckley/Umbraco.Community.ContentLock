using ContentLock.Notifications;

using Umbraco.Cms.Core.Events;

namespace ContentLock.AutoLock;

// Re-locking your own auto-lock makes it a manual lock; an auto-lock acquire marks its row again right after
public class AutoLockLockedNotificationHandler(IAutoLockRepository repository) : INotificationAsyncHandler<ContentLockedNotification>
{
    public async Task HandleAsync(ContentLockedNotification notification, CancellationToken cancellationToken)
    {
        if (await repository.HasAutoLockColumnsAsync())
        {
            await repository.ClearAutoLockAsync(notification.LockItem.Key, notification.LockItem.CheckedOutByKey);
        }
    }
}
