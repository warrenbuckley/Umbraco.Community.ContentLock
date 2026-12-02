using ContentLock.Migrations.v2;

using Microsoft.Extensions.Logging;

using Umbraco.Cms.Core.Packaging;

namespace ContentLock.Migrations;

// A plan of its own, so its steps are saved under a key that versions without Auto Lock never read
public class AutoLockMigrationPlan(ILogger<AutoLockMigrationPlan> logger)
    : PackageMigrationPlan("Umbraco.Community.ContentLock", "Umbraco.Community.ContentLock.AutoLock")
{
    protected override void DefinePlan()
        => From(InitialState)
            .To<AddIsAutoLockColumn>("ContentLock.AutoLock.AddIsAutoLockColumn")
            .To<AddAutoLockActivityColumns>("ContentLock.AutoLock.AddAutoLockActivityColumns");

    public override void ThrowOnUnknownInitialState(string state)
        => logger.LogWarning("Skipping the {Plan} migrations: step {State} was saved by a newer version", Name, state);
}
