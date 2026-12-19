using Umbraco.Cms.Infrastructure.Migrations;

namespace ContentLock.Migrations.v3
{
    /// <summary>
    /// Adds ContentLock's row to Umbraco's <c>umbracoLock</c> table (<see cref="Constants.DistributedLockId"/>), so lock and
    /// bulk unlock can take a write lock before they read (#183). Taking a lock whose row is missing throws.
    /// Safe to run again: it only adds the row when it isn't there. Follows Umbraco's own AddRelationsLock migration (17.10).
    /// </summary>
    public class AddContentLockDistributedLock : AsyncMigrationBase
    {
        public AddContentLockDistributedLock(IMigrationContext context)
            : base(context)
        {
        }

        protected override Task MigrateAsync()
        {
            // Plain SQL: Umbraco's LockDto is internal. Columns: id (primary key), value (int, not null), name (64, not null).
            var table = SqlSyntax.GetQuotedTableName(Umbraco.Cms.Core.Constants.DatabaseSchema.Tables.Lock);

            var exists = Database.ExecuteScalar<int>($"SELECT COUNT(*) FROM {table} WHERE id = @0", Constants.DistributedLockId) > 0;
            if (exists is false)
            {
                Database.Execute($"INSERT INTO {table} (id, value, name) VALUES (@0, 1, @1)", Constants.DistributedLockId, "ContentLock");
            }

            return Task.CompletedTask;
        }
    }
}
