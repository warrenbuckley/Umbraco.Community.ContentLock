using System.Data.Common;

using ContentLock.Exceptions;
using ContentLock.Interfaces;
using ContentLock.Models.Backoffice;
using ContentLock.Models.Database;
using ContentLock.Notifications;

using Microsoft.Extensions.Logging;

using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.Scoping;
using Umbraco.Extensions;

namespace ContentLock.Services
{
    public class ContentLockService : IContentLockService
    {
        private readonly ILogger<ContentLockService> _logger;
        private readonly IScopeProvider _scopeProvider;
        private readonly IUserService _userService;
        private readonly IAuditService _auditService;
        private readonly IUserIdKeyResolver _userIdKeyResolver;
        private readonly IIdKeyMap _idKeyMap;
        private readonly IEntityService _entityService;
        private readonly IEventAggregator _eventAggregator;

        public ContentLockService(ILogger<ContentLockService> logger,
            IScopeProvider scopeProvider,
            IUserService userService,
            IAuditService auditService,
            IUserIdKeyResolver userIdKeyResolver,
            IIdKeyMap idKeyMap,
            IEntityService entityService,
            IEventAggregator eventAggregator)
        {
            _logger = logger;
            _scopeProvider = scopeProvider;
            _userService = userService;
            _auditService = auditService;
            _userIdKeyResolver = userIdKeyResolver;
            _idKeyMap = idKeyMap;
            _entityService = entityService;
            _eventAggregator = eventAggregator;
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
                        LockedAtDate = DateTime.SpecifyKind(lockInfo.LockedAtDate, DateTimeKind.Utc)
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
                            LockedAtDate = DateTime.SpecifyKind(conLock.LockedAtDate, DateTimeKind.Utc)
                        });
                    }

                    return new ContentLockOverview
                    {
                        TotalResults = contentLocks.Count,
                        Items = items
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting lock overview");
                throw new ContentLockException("Error getting lock overview", ex);
            }
        }

        public async Task<ContentLockOverviewItem> LockContentAsync(Guid contentKey, Guid userKey)
        {
            _logger.LogInformation("Locking content {contentKey} for user {userKey}", contentKey, userKey);

            // Get the info about the locked item
            // This will be sent out via SignalR to all connected clients
            var contentNode = _entityService.Get(contentKey, UmbracoObjectTypes.Document) as IDocumentEntitySlim;
            if (contentNode == null)
            {
                _logger.LogWarning("Unable to lock node, as content node not found for key {contentKey}", contentKey);
                throw new ContentNotFoundException(contentKey);
            }

            var now = DateTime.UtcNow;
            bool locked;
            try
            {
                locked = await TryWriteLockAsync(contentKey, userKey, now);
                if (locked)
                {
                    // Convert Key to old style int's to use with AuditService
                    var contentNodeAsAnId = _idKeyMap.GetIdForKey(contentKey, UmbracoObjectTypes.Document).Result; // Inject and use IIdKeyMap
                    await _auditService.AddAsync(AuditType.Custom, userKey, contentNodeAsAnId, Umbraco.Cms.Core.Constants.ObjectTypes.Strings.Document, "Page Locked", "Page Locked");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error locking content {contentKey} for user {userKey}", contentKey, userKey);
                throw new ContentLockException($"Error locking content {contentKey} for user {userKey}", ex);
            }

            if (locked is false)
            {
                throw new ContentAlreadyLockedException(contentKey);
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

            await PublishContentLockedAsync(lockInfo);

            return lockInfo;
        }

        // The primary key decides between concurrent lockers
        private async Task<bool> TryWriteLockAsync(Guid contentKey, Guid userKey, DateTime now)
        {
            try
            {
                using (var scope = _scopeProvider.CreateScope(autoComplete: true))
                {
                    var relocked = await scope.Database.ExecuteAsync(scope.SqlContext.Sql()
                        .Update<ContentLocks>(u => u.Set(x => x.LockedAtDate, now))
                        .Where<ContentLocks>(x => x.ContentKey == contentKey && x.UserKey == userKey));

                    if (relocked == 0)
                    {
                        await scope.Database.InsertAsync(new ContentLocks { ContentKey = contentKey, UserKey = userKey, LockedAtDate = now });
                    }

                    return true;
                }
            }
            catch (DbException)
            {
                using (var scope = _scopeProvider.CreateScope(autoComplete: true))
                {
                    var holder = await scope.Database.SingleOrDefaultByIdAsync<ContentLocks>(contentKey);
                    if (holder == null)
                    {
                        throw;
                    }

                    return holder.UserKey == userKey;
                }
            }
        }

        public async Task UnlockContentAsync(Guid contentKey, Guid userKey)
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

            await PublishContentUnlockedAsync(contentKey, userKey);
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
