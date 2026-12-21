using System.Runtime.CompilerServices;

using ContentLock.Services;

using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Notifications;

namespace ContentLock.Notifications;

/// <summary>
/// Stops changes to content that someone else has locked, however they are made: the backoffice, the Management API or
/// <c>IContentService</c>. The rules are in <see cref="ContentLockEnforcer"/>.
/// </summary>
/// <remarks>
/// Sorting is allowed. Umbraco sends a <see cref="ContentSavingNotification"/> for the sorted pages, straight after a
/// <see cref="ContentSortingNotification"/> with the same instances, so this remembers which ones are being sorted.
/// </remarks>
public class LockedContentNotificationHandler :
    INotificationHandler<ContentSortingNotification>,
    INotificationAsyncHandler<ContentSavingNotification>,
    INotificationAsyncHandler<ContentPublishingNotification>,
    INotificationAsyncHandler<ContentUnpublishingNotification>,
    INotificationAsyncHandler<ContentMovingNotification>,
    INotificationAsyncHandler<ContentRollingBackNotification>
{
    // Static, as each notification gets a new handler. Entries go away with their content.
    private static readonly ConditionalWeakTable<IContent, object> BeingSorted = new();

    private readonly ContentLockEnforcer _enforcer;

    public LockedContentNotificationHandler(ContentLockEnforcer enforcer) => _enforcer = enforcer;

    public void Handle(ContentSortingNotification notification)
    {
        foreach (var content in notification.SortedEntities)
        {
            BeingSorted.AddOrUpdate(content, content.Key);
        }
    }

    // Also sent when unpublishing, so the message can't say "save"
    public Task HandleAsync(ContentSavingNotification notification, CancellationToken cancellationToken)
        => _enforcer.EnforceAsync(
            notification, notification.SavedEntities.Where(x => BeingSorted.Remove(x) is false).ToList(), "make this change");

    public Task HandleAsync(ContentPublishingNotification notification, CancellationToken cancellationToken)
        => _enforcer.EnforceAsync(notification, notification.PublishedEntities, "publish");

    public async Task HandleAsync(ContentUnpublishingNotification notification, CancellationToken cancellationToken)
    {
        await _enforcer.EnforceAsync(notification, notification.UnpublishedEntities, "unpublish");
        await _enforcer.WarnAboutLockedDescendantsAsync(notification, notification.UnpublishedEntities.ToList());
    }

    public Task HandleAsync(ContentMovingNotification notification, CancellationToken cancellationToken)
        => _enforcer.EnforceAsync(
            notification, notification.MoveInfoCollection.Select(x => x.Entity), "move", includeDescendants: true);

    public Task HandleAsync(ContentRollingBackNotification notification, CancellationToken cancellationToken)
        => _enforcer.EnforceAsync(notification, [notification.Entity], "roll back");
}
