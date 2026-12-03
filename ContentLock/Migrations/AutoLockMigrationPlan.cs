using ContentLock.Migrations.v2;

using Umbraco.Cms.Core.Packaging;

namespace ContentLock.Migrations;

// A plan of its own, so its steps are saved under a key that versions without Auto Lock never read
public class AutoLockMigrationPlan() : PackageMigrationPlan("Umbraco.Community.ContentLock", "Umbraco.Community.ContentLock.AutoLock")
{
    // Same reason as ContentLockMigrationPlan; both steps check what already exists
    public override bool IgnoreCurrentState => true;

    protected override void DefinePlan()
        => From(InitialState)
            .To<AddIsAutoLockColumn>("ContentLock.AutoLock.AddIsAutoLockColumn")
            .To<AddAutoLockActivityColumns>("ContentLock.AutoLock.AddAutoLockActivityColumns");
}
