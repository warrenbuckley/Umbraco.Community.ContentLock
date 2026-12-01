using ContentLock.Interfaces;
using ContentLock.Notifications;
using ContentLock.SignalR;

using Microsoft.AspNetCore.SignalR;

using Umbraco.Cms.Core.Events;

namespace ContentLock.AutoLock;

public class AutoLockUnlockedNotificationHandler(IHubContext<ContentLockHub, IContentLockHubEvents> hubContext)
    : INotificationAsyncHandler<ContentUnlockedNotification>
{
    public Task HandleAsync(ContentUnlockedNotification notification, CancellationToken cancellationToken)
        => hubContext.Clients.All.ReceiveLockUnlockedByUser(notification.ContentKey, notification.UnlockedByUserName, notification.UnlockedByUserKey);
}
