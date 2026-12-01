using ContentLock.Interfaces;
using ContentLock.SignalR;

using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Security;

namespace ContentLock.Notifications;

public class ContentSavedNotificationHandler(
    IContentLockService contentLockService,
    IHubContext<ContentLockHub, IContentLockHubEvents> contentLockHubContext,
    IBackOfficeSecurityAccessor backOfficeSecurityAccessor,
    ILogger<ContentSavedNotificationHandler> logger) : INotificationAsyncHandler<ContentSavedNotification>
{
    public async Task HandleAsync(ContentSavedNotification notification, CancellationToken cancellationToken)
    {
        try
        {
            var savedKeys = notification.SavedEntities.Select(x => x.Key).ToHashSet();
            var lockedKeys = await contentLockService.GetLockedContentKeysAsync(savedKeys);
            if (lockedKeys.Count == 0)
            {
                return;
            }

            var changedByKey = backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Key ?? Guid.Empty;
            foreach (var contentKey in lockedKeys)
            {
                await contentLockHubContext.Clients.All.ReceiveSuggestReload(contentKey, changedByKey);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Suggesting a reload to other viewers of saved locked content failed");
        }
    }
}
