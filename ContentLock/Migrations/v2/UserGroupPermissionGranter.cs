using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;

namespace ContentLock.Migrations.v2
{
    /// <summary>
    /// Adds a permission to every user group that exists when it runs. Groups created later don't get it.
    /// </summary>
    internal sealed class UserGroupPermissionGranter
    {
        private const int PageSize = 100;

        private readonly IUserGroupService _userGroupService;
        private readonly ILogger _logger;

        public UserGroupPermissionGranter(IUserGroupService userGroupService, ILogger logger)
        {
            _userGroupService = userGroupService;
            _logger = logger;
        }

        /// <summary>Adds <paramref name="permission"/> to every user group that doesn't already have it.</summary>
        public async Task GrantToAllGroupsAsync(string permission)
        {
            // Read every group first, so updating groups can't shift the pages being read
            var groups = new List<IUserGroup>();
            for (var skip = 0; ; skip += PageSize)
            {
                var page = await _userGroupService.GetAllAsync(skip, PageSize);
                groups.AddRange(page.Items);
                if (skip + PageSize >= page.Total) break;
            }

            foreach (var group in groups)
            {
                if (group.Permissions.Contains(permission))
                {
                    continue;
                }

                group.Permissions.Add(permission);
                var attempt = await _userGroupService.UpdateAsync(group, Umbraco.Cms.Core.Constants.Security.SuperUserKey);

                if (attempt.Success)
                {
                    _logger.LogInformation("ContentLock added the {Permission} permission to the {UserGroup} user group", permission, group.Name);
                }
                else
                {
                    // Carry on with the other groups: an admin can add the permission to this one by hand
                    _logger.LogWarning(attempt.Exception, "ContentLock couldn't add the {Permission} permission to the {UserGroup} user group: {Status}",
                        permission, group.Name, attempt.Status);
                }
            }
        }
    }
}
