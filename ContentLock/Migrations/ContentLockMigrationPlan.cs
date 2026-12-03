using ContentLock.Migrations.v1;
using Umbraco.Cms.Core.Packaging;

namespace ContentLock.Migrations
{
    public class ContentLockMigrationPlan : PackageMigrationPlan
    {
        public ContentLockMigrationPlan() : base("Umbraco.Community.ContentLock")
        {
        }

        // Start from the first step again: other versions of this package save steps this one doesn't know, which fails the boot from Umbraco 17.3, and every step checks what already exists
        public override bool IgnoreCurrentState => true;

        protected override void DefinePlan()
        {
            From(InitialState)
                .To<InitDatabaseTable>("ContentLock.InitDbTables")
                .To<AddUserPermissionToAdmins>("ContentLock.AddUserPermissionToAdmins");
        }
    }
}
