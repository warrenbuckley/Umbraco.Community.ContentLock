using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.IO;
using Umbraco.Cms.Core.PropertyEditors;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Strings;
using Umbraco.Cms.Infrastructure.Migrations;
using Umbraco.Cms.Infrastructure.Packaging;
using Umbraco.Extensions;

namespace ContentLock.Migrations.v2
{
    /// <summary>
    /// Gives every existing user group the Lock permission (<see cref="Constants.LockPermission"/>), on new installs
    /// and on upgrades, so nobody loses the Lock action. Admins can then remove it from groups that shouldn't lock pages.
    /// User groups created after this runs don't get it automatically.
    /// </summary>
    public class AddLockPermissionToUserGroups : AsyncPackageMigrationBase
    {
        private readonly IUserGroupService _userGroupService;
        private readonly ILogger<AddLockPermissionToUserGroups> _logger;
        private readonly DistributedCache _distributedCache;

        public AddLockPermissionToUserGroups(IPackagingService packagingService,
            IMediaService mediaService,
            MediaFileManager mediaFileManager,
            MediaUrlGeneratorCollection mediaUrlGenerators,
            IShortStringHelper shortStringHelper,
            IContentTypeBaseServiceProvider contentTypeBaseServiceProvider,
            IMigrationContext context,
            IOptions<PackageMigrationSettings> packageMigrationsSettings,
            IUserGroupService userGroupService,
            ILogger<AddLockPermissionToUserGroups> logger,
            DistributedCache distributedCache)
            : base(
                  packagingService,
                  mediaService,
                  mediaFileManager,
                  mediaUrlGenerators,
                  shortStringHelper,
                  contentTypeBaseServiceProvider,
                  context,
                  packageMigrationsSettings)
        {
            _userGroupService = userGroupService;
            _logger = logger;
            _distributedCache = distributedCache;
        }

        protected override async Task MigrateAsync()
        {
            await new UserGroupPermissionGranter(_userGroupService, _logger).GrantToAllGroupsAsync(Constants.LockPermission);

            // Umbraco suppresses notifications during migrations, so saving the groups doesn't refresh cached users.
            // UpdateAsync loads (and caches) the super user as the performing user, with the groups' old permissions,
            // so without this they can't lock until they sign in again (#184).
            _distributedCache.RefreshAllUserCache();
        }
    }
}
