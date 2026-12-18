using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.IO;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.PropertyEditors;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Strings;
using Umbraco.Cms.Infrastructure.Migrations;
using Umbraco.Cms.Infrastructure.Packaging;

namespace ContentLock.E2E.Migrations.v3
{
    /// <summary>
    /// Creates a "Team Leads" user group and a team lead user in it, for testing the Lock permission (#48).
    /// The group has the Unlocker permission but not Lock: a team lead who doesn't edit pages but clears
    /// other people's locks. Tests set the group's exact permissions before each test, so it doesn't matter
    /// whether ContentLock's own migration (which gives Lock to every existing group) runs before or after this.
    /// </summary>
    public class AddTeamLeadTestUser : AsyncPackageMigrationBase
    {
        private readonly IUserService _userService;
        private readonly IUserGroupService _userGroupService;
        private readonly IShortStringHelper _shortStringHelper;
        private readonly ILogger<AddTeamLeadTestUser> _logger;

        public AddTeamLeadTestUser(
            IPackagingService packagingService,
            IMediaService mediaService,
            MediaFileManager mediaFileManager,
            MediaUrlGeneratorCollection mediaUrlGenerators,
            IShortStringHelper shortStringHelper,
            IContentTypeBaseServiceProvider contentTypeBaseServiceProvider,
            IMigrationContext context,
            IOptions<PackageMigrationSettings> packageMigrationsSettings,
            IUserService userService,
            IUserGroupService userGroupService,
            ILogger<AddTeamLeadTestUser> logger)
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
            _userService = userService;
            _userGroupService = userGroupService;
            _shortStringHelper = shortStringHelper;
            _logger = logger;
        }

        protected override async Task MigrateAsync()
        {
            var superUserKey = Umbraco.Cms.Core.Constants.Security.SuperUserKey;

            // Local databases may already have the group and user from earlier test runs
            if (_userService.GetByEmail("teamlead@hackmakedo.com") is not null)
            {
                return;
            }

            var group = await _userGroupService.GetAsync("teamLeadsContentLockE2E");
            if (group is null)
            {
                group = await CreateGroupAsync(superUserKey);
            }

            await CreateUserAsync(superUserKey, group.Key);
        }

        private async Task<IUserGroup> CreateGroupAsync(Guid superUserKey)
        {
            var group = new UserGroup(_shortStringHelper)
            {
                Alias = "teamLeadsContentLockE2E",
                Name = "Team Leads (ContentLock E2E)",
                Icon = "icon-users",
                HasAccessToAllLanguages = true,
                StartContentId = Umbraco.Cms.Core.Constants.System.Root,
                StartMediaId = Umbraco.Cms.Core.Constants.System.Root,
                Permissions = new HashSet<string> { "Umb.Document.Read", Constants.Permission },
            };
            group.AddAllowedSection(Umbraco.Cms.Core.Constants.Applications.Content);

            var createGroupResult = await _userGroupService.CreateAsync(group, superUserKey);
            if (createGroupResult.Success is false)
            {
                _logger.LogError(createGroupResult.Exception, "Failed to create the Team Leads E2E user group: {Status}", createGroupResult.Status);
                throw new Exception($"Failed to create the Team Leads E2E user group: {createGroupResult.Status}");
            }

            return createGroupResult.Result;
        }

        private async Task CreateUserAsync(Guid superUserKey, Guid groupKey)
        {
            var createUserResult = await _userService.CreateAsync(superUserKey, new UserCreateModel
            {
                Name = "Team Lead",
                Email = "teamlead@hackmakedo.com",
                UserName = "teamlead@hackmakedo.com",
                Kind = UserKind.Default,
                UserGroupKeys = new HashSet<Guid> { groupKey },
            }, approveUser: true);

            if (createUserResult.Success is false)
            {
                _logger.LogError(createUserResult.Exception, "Failed to create the team lead E2E user: {Status}", createUserResult.Status);
                throw new Exception($"Failed to create the team lead E2E user: {createUserResult.Status}");
            }

            var changePassword = await _userService.ChangePasswordAsync(superUserKey, new ChangeUserPasswordModel
            {
                UserKey = createUserResult.Result.CreatedUser!.Key,
                OldPassword = createUserResult.Result.InitialPassword,
                NewPassword = "password1234"
            });

            if (changePassword.Success is false)
            {
                _logger.LogError(changePassword.Exception, "Failed to set the password for the team lead E2E user: {Status}", changePassword.Status);
                throw new Exception($"Failed to set the password for the team lead E2E user: {changePassword.Status}");
            }
        }
    }
}
