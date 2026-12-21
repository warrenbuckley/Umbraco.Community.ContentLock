using ContentLock.Interfaces;
using ContentLock.Models.Backoffice;
using ContentLock.Options;
using ContentLock.SignalR;

using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Security;

namespace ContentLock.Services;

/// <summary>
/// Decides whether a lock stops a change to content, and cancels the change if so. Shared by the notification handlers.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A backoffice user can't change a page someone else has locked. That includes Management API calls, and work
/// they started that Umbraco runs in the background. The Unlocker permission makes no difference: they have to unlock
/// the page first.</item>
/// <item>Code with no signed-in user is allowed and logged, unless <c>Enforcement:BlockBackgroundCode</c> is on.</item>
/// <item>Scheduled publishing is never stopped, as Umbraco would drop the schedule (#197).</item>
/// <item>Removing a page (delete, recycle bin) is stricter: see <see cref="EnforceRemovalAsync"/>.</item>
/// </list>
/// </remarks>
public sealed class ContentLockEnforcer
{
    // The message is sent in a response header, so it can't name every page in a large branch
    private const int MaxPagesInMessage = 3;

    private readonly IContentLockService _contentLockService;
    private readonly IHubContext<ContentLockHub, IContentLockHubEvents> _contentLockHubContext;
    private readonly IBackOfficeSecurityAccessor _backOfficeSecurityAccessor;
    private readonly IOptionsMonitor<ContentLockOptions> _options;
    private readonly ILogger<ContentLockEnforcer> _logger;

    public ContentLockEnforcer(
        IContentLockService contentLockService,
        IHubContext<ContentLockHub, IContentLockHubEvents> contentLockHubContext,
        IBackOfficeSecurityAccessor backOfficeSecurityAccessor,
        IOptionsMonitor<ContentLockOptions> options,
        ILogger<ContentLockEnforcer> logger)
    {
        _contentLockService = contentLockService;
        _contentLockHubContext = contentLockHubContext;
        _backOfficeSecurityAccessor = backOfficeSecurityAccessor;
        _options = options;
        _logger = logger;
    }

    private Guid? SignedInUserKey => _backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Key;

    /// <summary>The user making the change, including one who started the background operation we're in.</summary>
    private Guid? ActingUserKey => SignedInUserKey ?? BackgroundOperationContext.CurrentUserOperation?.UserKey;

    /// <summary>Cancels the change if someone else has locked any of the content.</summary>
    /// <param name="notification">The notification for the change.</param>
    /// <param name="content">The content being changed.</param>
    /// <param name="action">What is being done, to complete the message "Can't {action}".</param>
    /// <param name="includeDescendants">Also check the pages below the content, for changes that affect them too.</param>
    public async Task EnforceAsync<T>(
        CancelableObjectNotification<T> notification, IEnumerable<IContent> content, string action, bool includeDescendants = false)
        where T : class
    {
        var enforcement = _options.CurrentValue.Enforcement;
        if (enforcement.Enable is false)
        {
            return;
        }

        var userKey = ActingUserKey;
        var blockedBy = await GetLocksHeldByOthersAsync(content, userKey, includeDescendants);
        if (blockedBy.Count == 0)
        {
            return;
        }

        if (userKey is null && (BackgroundOperationContext.IsScheduledPublishing || enforcement.BlockBackgroundCode is false))
        {
            _logger.LogWarning(
                "Allowed '{Action}' although content is locked, as no backoffice user is signed in. {Locks}",
                action, Describe(blockedBy));
            return;
        }

        Cancel(notification, blockedBy, action);
    }

    /// <summary>
    /// Cancels deleting or trashing content if someone else has locked any of it, or a page below it.
    /// Otherwise releases the user's own locks on it.
    /// </summary>
    /// <remarks>
    /// Unlike other changes, this also stops code with no signed-in user, and a lock always protects its own page, even
    /// when enforcement is turned off. ContentLock did both before enforcement was added.
    /// </remarks>
    public async Task EnforceRemovalAsync<T>(CancelableObjectNotification<T> notification, IEnumerable<IContent> content, string action)
        where T : class
    {
        var userKey = ActingUserKey ?? Umbraco.Cms.Core.Constants.Security.SuperUserKey;
        var locks = await GetLocksAsync(content, includeDescendants: _options.CurrentValue.Enforcement.Enable);

        var blockedBy = locks.Where(x => x.CheckedOutByKey != userKey).ToList();
        if (blockedBy.Count > 0)
        {
            Cancel(notification, blockedBy, action);
            return;
        }

        var unlockedKeys = new List<Guid>();
        foreach (var ownLock in locks)
        {
            try
            {
                await _contentLockService.UnlockContentAsync(ownLock.Key, userKey);
                unlockedKeys.Add(ownLock.Key);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to unlock content with key {ContentKey} by user {UserKey}", ownLock.Key, userKey);
            }
        }

        // Notify all connected clients with SignalR that items have been unlocked
        if (unlockedKeys.Count > 0)
        {
            await _contentLockHubContext.Clients.All.RemoveLocksToClients(unlockedKeys);
        }
    }

    /// <summary>
    /// Tells the user when unpublishing a page also takes pages offline that someone else has locked. This is allowed, as
    /// the locked pages themselves aren't changed.
    /// </summary>
    public async Task WarnAboutLockedDescendantsAsync<T>(
        CancelableObjectNotification<T> notification, IReadOnlyCollection<IContent> content)
        where T : class
    {
        if (notification.Cancel || _options.CurrentValue.Enforcement.Enable is false || ActingUserKey is not { } userKey)
        {
            return;
        }

        var ownKeys = content.Select(x => x.Key).ToHashSet();
        var lockedBelow = (await GetLocksHeldByOthersAsync(content, userKey, includeDescendants: true))
            .Where(x => ownKeys.Contains(x.Key) is false)
            .ToList();

        if (lockedBelow.Count > 0)
        {
            notification.Messages.Add(new EventMessage(
                "Content Lock", $"Locked pages below this one are now offline too: {Describe(lockedBelow)}", EventMessageType.Warning));
        }
    }

    private async Task<List<ContentLockOverviewItem>> GetLocksHeldByOthersAsync(
        IEnumerable<IContent> content, Guid? userKey, bool includeDescendants)
        => (await GetLocksAsync(content, includeDescendants)).Where(x => x.CheckedOutByKey != userKey).ToList();

    private async Task<IReadOnlyList<ContentLockOverviewItem>> GetLocksAsync(IEnumerable<IContent> content, bool includeDescendants)
    {
        // A page that hasn't been saved yet can't be locked
        var keys = content.Where(x => x.HasIdentity).Select(x => x.Key).ToHashSet();
        return keys.Count == 0 ? [] : await _contentLockService.GetLocksAsync(keys, includeDescendants);
    }

    private void Cancel<T>(CancelableObjectNotification<T> notification, List<ContentLockOverviewItem> blockedBy, string action)
        where T : class
    {
        var message = $"Can't {action}: {Describe(blockedBy)}";
        notification.CancelOperation(new EventMessage("Content Lock", message, EventMessageType.Error));
        BackgroundOperationContext.CurrentUserOperation?.BlockedBy.AddRange(blockedBy);
        _logger.LogInformation("Content change cancelled by a content lock. {Message}", message);
    }

    private static string Describe(List<ContentLockOverviewItem> locks)
    {
        var named = string.Join(", ", locks.Take(MaxPagesInMessage).Select(x => $"'{x.NodeName}' is locked by {x.CheckedOutBy}"));
        var others = locks.Count - MaxPagesInMessage;
        return others switch
        {
            <= 0 => $"{named}.",
            1 => $"{named}, and 1 more page is locked.",
            _ => $"{named}, and {others} more pages are locked.",
        };
    }
}
