using ContentLock.Migrations.v2;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Services.OperationStatus;
using Xunit;

namespace ContentLock.Tests.Migrations;

/// <summary>
/// The migration that gives every existing user group the Lock permission (issue #48),
/// so nobody loses the Lock action when they install or upgrade.
/// </summary>
public class UserGroupPermissionGranterTests
{
    private const string Lock = Constants.LockPermission;

    private static IUserGroup Group(string name, params string[] permissions)
    {
        var group = Substitute.For<IUserGroup>();
        group.Name.Returns(name);
        group.Permissions.Returns(new HashSet<string>(permissions));
        return group;
    }

    private static IUserGroupService Service(IReadOnlyList<IUserGroup> groups)
    {
        var service = Substitute.For<IUserGroupService>();
        service.GetAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(ci =>
        {
            var skip = (int)ci[0];
            var take = (int)ci[1];
            return new PagedModel<IUserGroup>(groups.Count, groups.Skip(skip).Take(take));
        });
        service.UpdateAsync(Arg.Any<IUserGroup>(), Arg.Any<Guid>()).Returns(ci =>
            Attempt.SucceedWithStatus(UserGroupOperationStatus.Success, (IUserGroup)ci[0]));
        return service;
    }

    private static Task Grant(IUserGroupService service) =>
        new UserGroupPermissionGranter(service, NullLogger.Instance).GrantToAllGroupsAsync(Lock);

    [Fact]
    public async Task AddsThePermissionToEveryGroup_KeepingTheirOtherPermissions()
    {
        var admins = Group("Administrators", "Umb.Document.Read", Constants.Permission);
        var editors = Group("Editors", "Umb.Document.Read");
        var custom = Group("Team Leads");
        var service = Service([admins, editors, custom]);

        await Grant(service);

        admins.Permissions.Should().BeEquivalentTo(["Umb.Document.Read", Constants.Permission, Lock]);
        editors.Permissions.Should().BeEquivalentTo(["Umb.Document.Read", Lock]);
        custom.Permissions.Should().BeEquivalentTo([Lock]);
        await service.Received(3).UpdateAsync(Arg.Any<IUserGroup>(), Arg.Any<Guid>());
    }

    [Fact]
    public async Task SkipsGroupsThatAlreadyHaveIt()
    {
        var editors = Group("Editors", Lock);
        var service = Service([editors]);

        await Grant(service);

        await service.DidNotReceive().UpdateAsync(Arg.Any<IUserGroup>(), Arg.Any<Guid>());
    }

    [Fact]
    public async Task ReadsAllGroupsInOneCall()
    {
        var groups = Enumerable.Range(1, 250).Select(i => Group($"Group {i}")).ToList();
        var service = Service(groups);

        await Grant(service);

        groups.Should().OnlyContain(g => g.Permissions.Contains(Lock));
        await service.Received(1).GetAllAsync(Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public async Task CarriesOnWhenOneGroupCantBeSaved()
    {
        var broken = Group("Broken");
        var editors = Group("Editors");
        var service = Service([broken, editors]);
        service.UpdateAsync(broken, Arg.Any<Guid>())
            .Returns(Attempt.FailWithStatus(UserGroupOperationStatus.Unauthorized, broken));

        await Grant(service);

        await service.Received(1).UpdateAsync(editors, Arg.Any<Guid>());
    }
}
