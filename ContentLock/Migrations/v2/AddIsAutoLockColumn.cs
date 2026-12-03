using ContentLock.Models.Database;
using Umbraco.Cms.Infrastructure.Migrations;

namespace ContentLock.Migrations.v2;

public class AddIsAutoLockColumn(IMigrationContext context) : AsyncMigrationBase(context)
{
    protected override Task MigrateAsync()
    {
        if (TableExists(ContentLocks.TableName) is false)
        {
            // Package plans run in no fixed order; InitDatabaseTable skips a table that already exists
            Create.Table<AutoLockRow>().Do();
            return Task.CompletedTask;
        }

        const string columnName = "IsAutoLock";
        // Read every column: SQLite completes its schema transaction only at the end, and an early stop rolls back the migration
        var hasColumn = Context.SqlContext.SqlSyntax.GetColumnsInSchema(Context.Database).ToList()
            .Exists(c => c.TableName == ContentLocks.TableName && c.ColumnName == columnName);

        if (hasColumn is false)
        {
            AddColumn<AutoLockRow>(ContentLocks.TableName, columnName);
        }

        return Task.CompletedTask;
    }
}
