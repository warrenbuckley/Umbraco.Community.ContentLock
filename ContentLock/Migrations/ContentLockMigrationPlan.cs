using ContentLock.Migrations.v1;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Packaging;

namespace ContentLock.Migrations
{
    public class ContentLockMigrationPlan : PackageMigrationPlan
    {
        private readonly ILogger<ContentLockMigrationPlan> _logger;

        public ContentLockMigrationPlan(ILogger<ContentLockMigrationPlan> logger) : base("Umbraco.Community.ContentLock")
        {
            _logger = logger;
        }

        protected override void DefinePlan()
        {
            From(InitialState)
                .To<InitDatabaseTable>("ContentLock.InitDbTables")
                .To<AddUserPermissionToAdmins>("ContentLock.AddUserPermissionToAdmins");

            // Earlier Auto Lock builds saved these steps here, and versions that don't know them fail to start; AutoLockMigrationPlan adds those columns now
            From("ContentLock.AddIsAutoLockColumn").To("ContentLock.AddUserPermissionToAdmins");
            From("ContentLock.AddAutoLockActivityColumns").To("ContentLock.AddUserPermissionToAdmins");
        }

        public override void ThrowOnUnknownInitialState(string state)
            => _logger.LogWarning("Skipping the {Plan} migrations: step {State} was saved by a newer version", Name, state);
    }
}
