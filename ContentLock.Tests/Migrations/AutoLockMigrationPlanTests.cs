using ContentLock.Migrations;
using ContentLock.Migrations.v2;
using ContentLock.Models.Database;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Umbraco.Cms.Infrastructure.Migrations;
using Xunit;

namespace ContentLock.Tests.Migrations;

public class AutoLockMigrationPlanTests
{
    private static readonly string[] AllColumns = ["ContentKey", "UserKey", "LockedAtDate", "IsAutoLock", "AutoLockConnectionId", "AutoLockLastActivity"];

    private static AutoLockMigrationPlan Plan(ILogger<AutoLockMigrationPlan>? logger = null) => new(logger ?? NullLogger<AutoLockMigrationPlan>.Instance);

    private static async Task RunStepsAsync(SqliteContentLocks schema)
    {
        using var database = schema.OpenDatabase();
        var context = Substitute.For<IMigrationContext>();
        context.Database.Returns(database);
        context.SqlContext.Returns(database.SqlContext);
        await new AddIsAutoLockColumn(context).RunAsync();
        await new AddAutoLockActivityColumns(context).RunAsync();
    }

    [Fact]
    public void Plan_BelongsToTheContentLockPackageUnderItsOwnName()
    {
        var plan = Plan();

        plan.Validate();
        plan.PackageName.Should().Be("Umbraco.Community.ContentLock");
        plan.Name.Should().Be("Umbraco.Community.ContentLock.AutoLock");
        plan.FinalState.Should().Be("ContentLock.AutoLock.AddAutoLockActivityColumns");
    }

    [Fact]
    public void UnknownState_LogsAWarningInsteadOfFailingTheBoot()
    {
        var logger = Substitute.For<ILogger<AutoLockMigrationPlan>>();

        Plan(logger).Invoking(plan => plan.ThrowOnUnknownInitialState("ContentLock.AutoLock.FromANewerVersion")).Should().NotThrow();
        logger.Received(1).Log(LogLevel.Warning, Arg.Any<EventId>(), Arg.Any<Arg.AnyType>(), Arg.Any<Exception?>(), Arg.Any<Func<Arg.AnyType, Exception?, string>>());
    }

    [Fact]
    public async Task Steps_WithoutTable_CreateItWithEveryColumn()
    {
        using var schema = new SqliteContentLocks(table: false);

        await RunStepsAsync(schema);

        schema.Columns().Should().BeEquivalentTo(AllColumns);
    }

    [Fact]
    public async Task Steps_OnTheOriginalTable_AddTheAutoLockColumnsAndKeepItsLocks()
    {
        using var schema = new SqliteContentLocks(autoLockColumns: false);
        var contentKey = Guid.NewGuid();
        schema.Insert(new ContentLocks { ContentKey = contentKey, UserKey = Guid.NewGuid(), LockedAtDate = DateTime.UtcNow });

        await RunStepsAsync(schema);

        schema.Columns().Should().BeEquivalentTo(AllColumns);
        schema.AutoLockRows().Should().ContainSingle(row => row.ContentKey == contentKey && row.IsAutoLock == false);
    }

    [Fact]
    public async Task Steps_RunAgain_ChangeNothing()
    {
        using var schema = new SqliteContentLocks();

        await RunStepsAsync(schema);
        await RunStepsAsync(schema);

        schema.Columns().Should().BeEquivalentTo(AllColumns);
    }
}
