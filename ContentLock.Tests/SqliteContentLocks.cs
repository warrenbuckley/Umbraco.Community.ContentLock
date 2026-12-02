using ContentLock.Models.Database;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NPoco;
using NPoco.FluentMappings;
using NSubstitute;
using Umbraco.Cms.Core.Configuration;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Infrastructure.Migrations.Install;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Infrastructure.Persistence.DatabaseModelDefinitions;
using Umbraco.Cms.Infrastructure.Scoping;
using Umbraco.Cms.Persistence.Sqlite.Mappers;
using Umbraco.Cms.Persistence.Sqlite.Services;
using Umbraco.Extensions;

namespace ContentLock.Tests;

internal sealed class SqliteContentLocks : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"contentlock-tests-{Guid.NewGuid():N}.sqlite");
    private readonly MapperCollection _mappers = [new SqlitePocoGuidMapper()];
    private readonly ISqlContext _sqlContext;
    private readonly DatabaseSchemaCreatorFactory _schemaCreatorFactory = new(
        NullLogger<DatabaseSchemaCreator>.Instance, NullLoggerFactory.Instance, Substitute.For<IUmbracoVersion>(),
        Substitute.For<IEventAggregator>(), Substitute.For<IOptionsMonitor<InstallDefaultDataSettings>>());

    public IScopeProvider ScopeProvider { get; } = Substitute.For<IScopeProvider>();

    public SqliteContentLocks(bool autoLockColumns = true, bool table = true)
    {
        var syntax = new SqliteSyntaxProvider(Microsoft.Extensions.Options.Options.Create(new GlobalSettings()), NullLogger<SqliteSyntaxProvider>.Instance);
        _sqlContext = new SqlContext(syntax, DatabaseType.SQLite, new FluentPocoDataFactory((type, _) => new PocoDataBuilder(type, _mappers).Init(), _mappers));
        if (table)
        {
            using var database = CreateDatabase();
            syntax.HandleCreateTable(database, DefinitionFactory.GetTableDefinition(autoLockColumns ? typeof(AutoLockRow) : typeof(ContentLocks), syntax));
        }

        ScopeProvider.CreateScope(default, default, default, default, default, default, default).ReturnsForAnyArgs(_ => CreateScope());
    }

    public UmbracoDatabase OpenDatabase() => CreateDatabase();

    public List<string> Columns()
    {
        using var database = CreateDatabase();
        return [.. _sqlContext.SqlSyntax.GetColumnsInSchema(database).Where(c => c.TableName == ContentLocks.TableName).Select(c => c.ColumnName)];
    }

    public List<ContentLocks> Rows()
    {
        using var database = CreateDatabase();
        return database.Fetch<ContentLocks>(_sqlContext.Sql().SelectAll().From<ContentLocks>());
    }

    public List<AutoLockRow> AutoLockRows()
    {
        using var database = CreateDatabase();
        return database.Fetch<AutoLockRow>(_sqlContext.Sql().SelectAll().From<AutoLockRow>());
    }

    public void Insert<T>(T row)
    {
        using var database = CreateDatabase();
        database.Insert(row);
    }

    public void AddAutoLockColumns()
    {
        using var database = CreateDatabase();
        database.Execute("ALTER TABLE ContentLocks ADD IsAutoLock INTEGER NOT NULL DEFAULT 0");
        database.Execute("ALTER TABLE ContentLocks ADD AutoLockConnectionId TEXT NULL");
        database.Execute("ALTER TABLE ContentLocks ADD AutoLockLastActivity TEXT NULL");
    }

    public void Dispose() => System.IO.File.Delete(_file);

    private UmbracoDatabase CreateDatabase() => new(
        $"Data Source={_file};Pooling=False", _sqlContext, SqliteFactory.Instance, NullLogger<UmbracoDatabase>.Instance, null, _schemaCreatorFactory, _mappers);

    private IScope CreateScope()
    {
        var database = CreateDatabase();
        var scope = Substitute.For<IScope>();
        scope.Database.Returns(database);
        scope.SqlContext.Returns(_sqlContext);
        scope.When(s => s.Dispose()).Do(_ => database.Dispose());
        return scope;
    }
}
