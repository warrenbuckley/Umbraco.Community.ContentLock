using ContentLock.Interfaces;
using ContentLock.Models;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;
using Xunit;

namespace ContentLock.Tests.Integration;

/// <summary>
/// #184: the permission migrations save user groups while Umbraco's notifications (and so its cache refreshers) are
/// suppressed. The super user, loaded during the migration as the user performing the change, stayed cached with the
/// groups' old permissions until they signed in again.
///
/// These tests don't sign in: they check what the super user can do straight after install, as an admin whose session
/// started before an upgrade would.
/// </summary>
public class PermissionMigrationTests : IClassFixture<ContentLockSiteFactory>
{
    private static readonly Guid SuperUserKey = Umbraco.Cms.Core.Constants.Security.SuperUserKey;
    private readonly ContentLockSiteFactory _site;

    public PermissionMigrationTests(ContentLockSiteFactory site) => _site = site;

    [Fact]
    public async Task After_install_the_super_user_can_lock_a_page_without_signing_in_again()
    {
        var services = await _site.StartAsync();
        var page = services.GetRequiredService<IEntityService>().GetAll(UmbracoObjectTypes.Document).First().Key;

        using var scope = services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<IContentLockService>().TryLockContentAsync(page, SuperUserKey);

        result.Outcome.Should().Be(LockContentOutcome.Locked);
    }

    [Fact]
    public async Task After_install_the_super_user_can_bulk_unlock_without_signing_in_again()
    {
        var services = await _site.StartAsync();

        // Bulk unlock needs the Unlocker permission, which the install gives the Administrators group
        using var scope = services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<IContentLockService>().TryBulkUnlockAsync([], SuperUserKey);

        result.Outcome.Should().Be(BulkUnlockOutcome.Unlocked);
    }
}
