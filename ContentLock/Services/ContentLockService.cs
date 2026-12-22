using ContentLock.Exceptions;
using ContentLock.Extensions;
using ContentLock.Interfaces;
using ContentLock.Models;
using ContentLock.Models.Backoffice;
using ContentLock.Models.Database;
using ContentLock.Notifications;
using ContentLock.Options;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.Scoping;

namespace ContentLock.Services
{
    public class ContentLockService : IContentLockService
    {
        // SQL Server allows 2100 parameters in a query
        private const int MaxKeysPerQuery = 2000;

        private readonly ILogger<ContentLockService> _logger;
        private readonly IScopeProvider _scopeProvider;
        private readonly IUserService _userService;
        private readonly IAuditService _auditService;
        private readonly IUserIdKeyResolver _userIdKeyResolver;
        private readonly IIdKeyMap _idKeyMap;
        private readonly IEntityService _entityService;
        private readonly IEventAggregator _eventAggregator;
        private readonly IOptionsMonitor<ContentLockOptions> _options;

        public ContentLockService(ILogger<ContentLockService> logger,
            IScopeProvider scopeProvider,
            IUserService userService,
            IAuditService auditService,
            IUserIdKeyResolver userIdKeyResolver,
            IIdKeyMap idKeyMap,
            IEntityService entityService,
            IEventAggregator eventAggregator,
            IOptionsMonitor<ContentLockOptions> options)
        {
            _logger = logger;
            _scopeProvider = scopeProvider;
            _userService = userService;
            _auditService = auditService;
            _userIdKeyResolver = userIdKeyResolver;
            _idKeyMap = idKeyMap;
            _entityService = entityService;
            _eventAggregator = eventAggregator;
            _options = options;
        }

        /// <summary>
        /// Publishes <see cref="ContentLockedNotification"/>. Wrapped so a third-party
        /// handler that throws can never prevent a lock from succeeding.
        /// </summary>
        internal async Task PublishContentLockedAsync(ContentLockOverviewItem lockItem)
        {
            try
            {
                await _eventAggregator.PublishAsync(new ContentLockedNotification(lockItem), CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A ContentLockedNotification handler threw an exception for content {contentKey}", lockItem.Key);
            }
        }

        /// <summary>
        /// Resolves the acting user's display name and publishes <see cref="ContentUnlockedNotification"/>.
        /// Wrapped so a third-party handler that throws can never prevent an unlock from succeeding.
        /// </summary>
        internal async Task PublishContentUnlockedAsync(Guid contentKey, Guid unlockedByUserKey)
        {
            var user = await _userService.GetAsync(unlockedByUserKey);
            var userName = user?.Name ?? "Unknown";

            try
            {
                await _eventAggregator.PublishAsync(
                    new ContentUnlockedNotification(contentKey, unlockedByUserKey, userName),
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A ContentUnlockedNotification handler threw an exception for content {contentKey}", contentKey);
            }
        }

        public async Task<ContentLockStatus> GetLockInfoAsync(Guid contentKey, Guid userKey)
        {
            try
            {
                using (var scope = _scopeProvider.CreateScope(autoComplete: true))
                {
                    var lockInfo = scope.Database.SingleOrDefaultById<ContentLocks>(contentKey);
                    if (lockInfo == null)
                    {
                        return new ContentLockStatus
                        {
                            IsLocked = false
                        };
                    }

                    var user = await _userService.GetAsync(lockInfo.UserKey);
                    var userName = user?.Name ?? "Unknown";

                    return new ContentLockStatus
                    {
                        IsLocked = true,
                        LockedByKey = lockInfo.UserKey,
                        LockedByName = userName,
                        LockedBySelf = userKey == lockInfo.UserKey,
                        LockedAtDate = lockInfo.LockedAtDate
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting lock info for content {contentKey}", contentKey);
                throw new ContentLockException($"Error getting lock info for content {contentKey}", ex);
            }
        }

        public async Task<ContentLockOverview> GetLockOverviewAsync()
        {
            try
            {
                using (var scope = _scopeProvider.CreateScope(autoComplete: true))
                {
                    var contentLocks = scope.Database.Fetch<ContentLocks>();

                    return new ContentLockOverview
                    {
                        TotalResults = contentLocks.Count,
                        Items = await ToOverviewItemsAsync(contentLocks)
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting lock overview");
                throw new ContentLockException("Error getting lock overview", ex);
            }
        }

        /// <summary>Adds the page and user details to locks. Leaves out locks whose page no longer exists.</summary>
        private async Task<List<ContentLockOverviewItem>> ToOverviewItemsAsync(IEnumerable<ContentLocks> contentLocks)
        {
            var items = new List<ContentLockOverviewItem>();

            foreach (var conLock in contentLocks)
            {
                var contentNode = _entityService.Get(conLock.ContentKey, UmbracoObjectTypes.Document) as IDocumentEntitySlim;
                if (contentNode == null)
                {
                    _logger.LogWarning("Content node not found for key {contentKey}", conLock.ContentKey);
                    continue;
                }

                var user = await _userService.GetAsync(conLock.UserKey);
                var userName = user?.Name ?? "Unknown";

                items.Add(new ContentLockOverviewItem
                {
                    Key = conLock.ContentKey,
                    NodeName = contentNode.Name ?? "Unknown",
                    ContentType = contentNode.ContentTypeAlias,
                    CheckedOutBy = userName,
                    CheckedOutByKey = conLock.UserKey,
                    LastEdited = contentNode.UpdateDate,
                    LockedAtDate = conLock.LockedAtDate
                });
            }

            return items;
        }

        public async Task<IReadOnlyList<ContentLockOverviewItem>> GetLocksAsync(IReadOnlySet<Guid> contentKeys, bool includeDescendants = false)
        {
            try
            {
                using (var scope = _scopeProvider.CreateScope(autoComplete: true))
                {
                    // A page is its own match, plus every page whose path starts with its path if descendants are included
                    var descendantPath = scope.SqlContext.SqlSyntax.GetConcat("page.path", "',%'");
                    var sql = includeDescendants
                        ? $"""
                           SELECT DISTINCT cl.ContentKey, cl.UserKey, cl.LockedAtDate
                           FROM {ContentLocks.TableName} cl
                           INNER JOIN umbracoNode locked ON locked.uniqueId = cl.ContentKey
                           INNER JOIN umbracoNode page ON page.id = locked.id OR locked.path LIKE {descendantPath}
                           WHERE page.uniqueId IN (@keys)
                           """
                        : $"SELECT * FROM {ContentLocks.TableName} WHERE ContentKey IN (@keys)";

                    var contentLocks = new List<ContentLocks>();
                    foreach (var keys in contentKeys.Chunk(MaxKeysPerQuery))
                    {
                        contentLocks.AddRange(await scope.Database.FetchAsync<ContentLocks>(sql, [new { keys }]));
                    }

                    return await ToOverviewItemsAsync(contentLocks.DistinctBy(x => x.ContentKey));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting the locks on the provided content keys");
                throw new ContentLockException("Error getting the locks on the provided content keys", ex);
            }
        }

        public async Task<LockContentResult> TryLockContentAsync(Guid contentKey, Guid userKey)
        {
            // Only users with the Lock permission can take a lock
            var user = await _userService.GetAsync(userKey);
            if (user?.HasContentLockPermission() is not true)
            {
                return LockContentResult.NotAllowed();
            }

            var releasedLocks = new List<ContentLockOverviewItem>();
            ContentLockOverviewItem lockItem;

            // One outer scope: releasing old locks and taking the new one are committed together, or not at all.
            // The existing read/write methods create nested scopes, which join this one.
            using (var scope = _scopeProvider.CreateScope())
            {
                // Take the write lock before the first read, so that check and write happen together, one request at a
                // time. On SQLite a transaction that reads first and then writes fails with SQLITE_BUSY_SNAPSHOT if
                // another connection commits in between, after waiting out the busy timeout (#183).
                scope.WriteLock(Constants.DistributedLockId);

                var existingLock = await GetLockInfoAsync(contentKey, userKey);
                if (existingLock.IsLocked && existingLock.LockedByKey != userKey)
                {
                    return LockContentResult.AlreadyLockedByAnotherUser(existingLock);
                }

                // ContentLock:LockLimit (read on every call, so changes apply without a restart).
                // Only read all locks when a limit is set.
                var lockLimit = _options.CurrentValue.LockLimit;
                if (lockLimit.MaxLocksPerUser > 0)
                {
                    var overview = await GetLockOverviewAsync();
                    var decision = LockLimitPolicy.Evaluate(overview.Items, userKey, contentKey, lockLimit);
                    if (decision.Allowed is false)
                    {
                        return LockContentResult.LockLimitReached(lockLimit.MaxLocksPerUser);
                    }

                    foreach (var lockToRelease in decision.LocksToRelease)
                    {
                        await UnlockContentCoreAsync(lockToRelease.Key, userKey);
                        releasedLocks.Add(lockToRelease);
                    }
                }

                lockItem = await LockContentCoreAsync(contentKey, userKey);
                scope.Complete();
            }

            // Only tell other code about changes once they are saved
            foreach (var released in releasedLocks)
            {
                await PublishContentUnlockedAsync(released.Key, userKey);
            }
            await PublishContentLockedAsync(lockItem);

            return LockContentResult.Locked(lockItem, releasedLocks);
        }

        public async Task<UnlockContentResult> TryUnlockContentAsync(Guid contentKey, Guid userKey)
        {
            ContentLockStatus existingLock;
            using (var scope = _scopeProvider.CreateScope())
            {
                // Before the first read, as in TryLockContentAsync. Otherwise the lock can change hands between the
                // check and the delete, and the delete (by page) would remove the new holder's lock.
                scope.WriteLock(Constants.DistributedLockId);

                existingLock = await GetLockInfoAsync(contentKey, userKey);
                if (existingLock.IsLocked is false)
                {
                    return UnlockContentResult.NotLocked();
                }

                // Only the user holding the lock, or a user with the Unlocker permission, can unlock it.
                // Releasing your own lock deliberately needs no permission, not even Lock: if an admin removes the
                // Lock permission while a user holds locks, they can still release them, so pages aren't left stuck.
                if (existingLock.LockedByKey != userKey && await HasUnlockerPermissionAsync(userKey) is false)
                {
                    return UnlockContentResult.NotAllowed(existingLock);
                }

                await UnlockContentCoreAsync(contentKey, userKey);
                scope.Complete();
            }

            // Only tell other code about the change once it is saved
            await PublishContentUnlockedAsync(contentKey, userKey);
            return UnlockContentResult.Unlocked(existingLock);
        }

        public async Task<BulkUnlockResult> TryBulkUnlockAsync(IEnumerable<Guid> contentKeys, Guid userKey)
        {
            if (await HasUnlockerPermissionAsync(userKey) is false)
            {
                return BulkUnlockResult.NotAllowed();
            }

            var unlockedKeys = new List<Guid>();

            // One outer scope: either every unlock is saved, or none are
            using (var scope = _scopeProvider.CreateScope())
            {
                // Before the first read, as in TryLockContentAsync (#183)
                scope.WriteLock(Constants.DistributedLockId);

                foreach (var contentKey in contentKeys.Distinct())
                {
                    var existingLock = await GetLockInfoAsync(contentKey, userKey);
                    if (existingLock.IsLocked is false)
                    {
                        continue;
                    }

                    await UnlockContentCoreAsync(contentKey, userKey);
                    unlockedKeys.Add(contentKey);
                }

                scope.Complete();
            }

            // Only tell other code about changes once they are saved
            foreach (var contentKey in unlockedKeys)
            {
                await PublishContentUnlockedAsync(contentKey, userKey);
            }

            return BulkUnlockResult.Unlocked(unlockedKeys);
        }

        /// <summary>
        /// Whether the user has the <c>ContentLock.Unlocker</c> permission. False when the user can't be found.
        /// </summary>
        private async Task<bool> HasUnlockerPermissionAsync(Guid userKey)
        {
            var user = await _userService.GetAsync(userKey);
            return user?.HasContentUnlockPermission() ?? false;
        }

        public async Task<ContentLockOverviewItem> LockContentAsync(Guid contentKey, Guid userKey)
        {
            var lockInfo = await LockContentCoreAsync(contentKey, userKey);
            await PublishContentLockedAsync(lockInfo);
            return lockInfo;
        }

        /// <summary>Saves the lock and its audit entry, without publishing <see cref="ContentLockedNotification"/>.</summary>
        private async Task<ContentLockOverviewItem> LockContentCoreAsync(Guid contentKey, Guid userKey)
        {
            _logger.LogInformation("Locking content {contentKey} for user {userKey}", contentKey, userKey);

            var now = DateTime.Now;
            try
            {
                using (var scope = _scopeProvider.CreateScope(autoComplete: true))
                {
                    await scope.Database.SaveAsync(new ContentLocks { 
                        ContentKey = contentKey,
                        UserKey = userKey,
                        LockedAtDate = now
                    });
                }

                // Convert Key to old style int's to use with AuditService
                var contentNodeAsAnId = _idKeyMap.GetIdForKey(contentKey, UmbracoObjectTypes.Document).Result; // Inject and use IIdKeyMap
                await _auditService.AddAsync(AuditType.Custom, userKey, contentNodeAsAnId, Umbraco.Cms.Core.Constants.ObjectTypes.Strings.Document, "Page Locked", "Page Locked");

            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error locking content {contentKey} for user {userKey}", contentKey, userKey);
                throw new ContentLockException($"Error locking content {contentKey} for user {userKey}", ex);
            }

            // Get the info about the locked item
            // This will be sent out via SignalR to all connected clients
            var contentNode = _entityService.Get(contentKey, UmbracoObjectTypes.Document) as IDocumentEntitySlim;
            if (contentNode == null)
            {
                _logger.LogWarning("Unable to lock node, as content node not found for key {contentKey}", contentKey);
                throw new ContentLockException($"Unable to lock node, as content node not found for key {contentKey}");
            }

            var user = await _userService.GetAsync(userKey);
            var userName = user?.Name ?? "Unknown";

            var lockInfo = new ContentLockOverviewItem
            {
                Key = contentKey,
                NodeName = contentNode.Name ?? "Unknown",
                ContentType = contentNode.ContentTypeAlias,
                CheckedOutBy = userName,
                CheckedOutByKey = userKey,
                LastEdited = contentNode.UpdateDate,
                LockedAtDate = now
            };

            return lockInfo;
        }

        public async Task UnlockContentAsync(Guid contentKey, Guid userKey)
        {
            await UnlockContentCoreAsync(contentKey, userKey);
            await PublishContentUnlockedAsync(contentKey, userKey);
        }

        /// <summary>Deletes the lock and adds its audit entry, without publishing <see cref="ContentUnlockedNotification"/>.</summary>
        private async Task UnlockContentCoreAsync(Guid contentKey, Guid userKey)
        {
            _logger.LogInformation("Unlocking content {contentKey} for user {userKey}", contentKey, userKey);

            try
            {
                using (var scope = _scopeProvider.CreateScope(autoComplete: true))
                {
                    await scope.Database.DeleteAsync(new ContentLocks { ContentKey = contentKey, UserKey = userKey });
                }

                // Convert Key to old style int's to use with AuditService
                var contentNodeAsAnId = _idKeyMap.GetIdForKey(contentKey, UmbracoObjectTypes.Document).Result;
                await _auditService.AddAsync(AuditType.Custom, userKey, contentNodeAsAnId, Umbraco.Cms.Core.Constants.ObjectTypes.Strings.Document, "Page Unlocked", "Page Unlocked");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error unlocking content {contentKey} for user {userKey}", contentKey, userKey);
                throw new ContentLockException($"Error unlocking content {contentKey} for user {userKey}", ex);
            }
        }

        public async Task<IReadOnlySet<Guid>> GetLockedContentKeysAsync(IReadOnlySet<Guid> keys)
        {
            try
            {
                if (keys == null || keys.Count == 0)
                {
                    return new HashSet<Guid>();
                }

                using (var scope = _scopeProvider.CreateScope(autoComplete: true))
                {
                    // Fetch all locks in a single query
                    var allLocks = await scope.Database.FetchAsync<ContentLocks>();

                    var lockedKeys = new HashSet<Guid>(
                        allLocks
                            .Where(x => keys.Contains(x.ContentKey))
                            .Select(x => x.ContentKey));

                    return lockedKeys;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting locked keys for provided content keys");
                throw new ContentLockException("Error getting locked keys for provided content keys", ex);
            }
        }
    }
}
