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
            // One call: GetAllAsync loads every group and only applies skip/take in memory, so paging gains nothing.
            // Read them all before updating any.
            var groups = (await _userGroupService.GetAllAsync(0, int.MaxValue)).Items.ToList();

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
