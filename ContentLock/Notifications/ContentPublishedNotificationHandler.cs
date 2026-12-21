using System.Runtime.CompilerServices;

using ContentLock.Interfaces;
using ContentLock.Options;
using ContentLock.SignalR;

using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Services;

namespace ContentLock.Notifications;

/// <summary>
/// Removes content locks when the locked content is published,
/// if <see cref="ContentLockOptions.UnlockOnPublish"/> is enabled.
/// </summary>
/// <remarks>
/// A lock is only removed when the user who published the content is the user holding the lock.
/// The publisher is read from <see cref="Umbraco.Cms.Core.Models.IContent.PublisherId"/> rather than
/// the current backoffice user, because Umbraco runs some publishes in the background with no HTTP
/// request (publish with descendants, scheduled publishing).
/// <para>
/// Umbraco also sends <see cref="ContentPublishedNotification"/> for content nobody published: pages moved by a sort,
/// and published descendants of a page that goes back online. Their PublisherId is still whoever published them last,
/// so they must be ignored (#198). Only content that is really being published gets a
/// <see cref="ContentPublishingNotification"/> first, so this remembers which content that was.
/// </para>
/// </remarks>
public class ContentPublishedNotificationHandler :
    INotificationHandler<ContentPublishingNotification>,
    INotificationAsyncHandler<ContentPublishedNotification>
{
    // Umbraco sends the same IContent instance in both notifications. Static, as each notification gets a new handler.
    // Entries go away with their content, so a publish that is cancelled or fails leaves nothing behind.
    private static readonly ConditionalWeakTable<IContent, object> BeingPublished = new();

    private readonly IContentLockService _contentLockService;
    private readonly IHubContext<ContentLockHub, IContentLockHubEvents> _contentLockHubContext;
    private readonly IUserIdKeyResolver _userIdKeyResolver;
    private readonly IOptionsMonitor<ContentLockOptions> _options;
    private readonly ILogger<ContentPublishedNotificationHandler> _logger;

    public ContentPublishedNotificationHandler(
        IContentLockService contentLockService,
        IHubContext<ContentLockHub, IContentLockHubEvents> contentLockHubContext,
        IUserIdKeyResolver userIdKeyResolver,
        IOptionsMonitor<ContentLockOptions> options,
        ILogger<ContentPublishedNotificationHandler> logger)
    {
        _contentLockService = contentLockService;
        _contentLockHubContext = contentLockHubContext;
        _userIdKeyResolver = userIdKeyResolver;
        _options = options;
        _logger = logger;
    }

    public void Handle(ContentPublishingNotification notification)
    {
        foreach (var content in notification.PublishedEntities)
        {
            BeingPublished.AddOrUpdate(content, content.Key);
        }
    }

    public async Task HandleAsync(ContentPublishedNotification notification, CancellationToken cancellationToken)
    {
        // Remove() is true only for content that was really published. Done before checking the option, so nothing is left
        // over if the option is turned on later.
        var published = notification.PublishedEntities.Where(BeingPublished.Remove).ToList();

        if (_options.CurrentValue.UnlockOnPublish is false)
        {
            return;
        }

        // Content key -> id of the user who published it
        var publisherIdByContentKey = new Dictionary<Guid, int?>();
        foreach (var content in published)
        {
            publisherIdByContentKey[content.Key] = content.PublisherId;
        }

        if (publisherIdByContentKey.Count == 0)
        {
            return;
        }

        var allLocks = await _contentLockService.GetLockOverviewAsync();
        var lockedPublishedItems = allLocks.Items
            .Where(x => publisherIdByContentKey.ContainsKey(x.Key))
            .ToList();

        if (lockedPublishedItems.Count == 0)
        {
            _logger.LogTrace("None of the published content is locked. Nothing for us to do here.");
            return;
        }

        var publisherKeyById = new Dictionary<int, Guid?>();
        var unlockedKeys = new List<Guid>();

        foreach (var lockedItem in lockedPublishedItems)
        {
            var publisherKey = await ResolvePublisherKeyAsync(publisherIdByContentKey[lockedItem.Key], publisherKeyById);
            if (publisherKey is null || publisherKey.Value != lockedItem.CheckedOutByKey)
            {
                _logger.LogDebug(
                    "Not removing the lock on {NodeName} [{ContentKey}] after publish, as it was not published by the lock holder",
                    lockedItem.NodeName,
                    lockedItem.Key);
                continue;
            }

            try
            {
                await _contentLockService.UnlockContentAsync(lockedItem.Key, publisherKey.Value);
                unlockedKeys.Add(lockedItem.Key);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to remove the lock on {ContentKey} after publish", lockedItem.Key);
            }
        }

        if (unlockedKeys.Count > 0)
        {
            await _contentLockHubContext.Clients.All.RemoveLocksToClients(unlockedKeys);
        }
    }

    private async Task<Guid?> ResolvePublisherKeyAsync(int? publisherId, Dictionary<int, Guid?> cache)
    {
        if (publisherId.HasValue is false)
        {
            return null;
        }

        if (cache.TryGetValue(publisherId.Value, out var cached))
        {
            return cached;
        }

        Guid? key;
        try
        {
            key = await _userIdKeyResolver.GetAsync(publisherId.Value);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not resolve the user key for publisher id {PublisherId}", publisherId.Value);
            key = null;
        }

        cache[publisherId.Value] = key;
        return key;
    }
}
