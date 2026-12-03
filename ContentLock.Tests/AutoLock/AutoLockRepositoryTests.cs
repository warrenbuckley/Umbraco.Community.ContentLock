using System.Data.Common;
using ContentLock.AutoLock;
using ContentLock.Models.Database;
using ContentLock.Options;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Infrastructure.Persistence.SqlSyntax;
using Umbraco.Cms.Infrastructure.Scoping;
using Xunit;

namespace ContentLock.Tests.AutoLock;

public class AutoLockRepositoryTests
{
    private static readonly Guid Content = Guid.NewGuid();
    private static readonly Guid Editor = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 10, 29, 12, 0, 0, DateTimeKind.Utc);

    private readonly IUmbracoDatabase _database = Substitute.For<IUmbracoDatabase>();
    private readonly TimeProvider _time = Substitute.For<TimeProvider>();
    private readonly ContentLockOptions _options = new() { AutoLock = { Enable = true } };
    private readonly IOptionsMonitor<ContentLockOptions> _monitor = Substitute.For<IOptionsMonitor<ContentLockOptions>>();
    private readonly AutoLockRepository _repository;
    private DateTimeOffset _now = new(Now);

    public AutoLockRepositoryTests()
    {
        var scope = Substitute.For<IScope>();
        scope.Database.Returns(_database);
        var scopeProvider = Substitute.For<IScopeProvider>();
        scopeProvider.CreateScope(default, default, default, default, default, default, default).ReturnsForAnyArgs(scope);
        _time.GetUtcNow().Returns(_ => _now);
        _monitor.CurrentValue.Returns(_ => _options);
        _repository = Repository(scopeProvider);
    }

    private AutoLockRepository Repository(IScopeProvider scopeProvider, ILogger<AutoLockRepository>? logger = null)
        => new(scopeProvider, _time, _monitor, logger ?? NullLogger<AutoLockRepository>.Instance);

    private AutoLockRepository Repository(ControlledSchema schema, ILogger<AutoLockRepository>? logger = null)
    {
        var syntax = Substitute.For<ISqlSyntaxProvider>();
        syntax.GetColumnsInSchema(Arg.Any<NPoco.IDatabase>()).Returns(_ => schema.Read());
        var sqlContext = Substitute.For<ISqlContext>();
        sqlContext.SqlSyntax.Returns(syntax);
        var scope = Substitute.For<IScope>();
        scope.SqlContext.Returns(sqlContext);
        var scopeProvider = Substitute.For<IScopeProvider>();
        scopeProvider.CreateScope(default, default, default, default, default, default, default).ReturnsForAnyArgs(scope);
        return Repository(scopeProvider, logger);
    }

    private static void ReceivedWarnings(ILogger<AutoLockRepository> logger, int count)
        => logger.Received(count).Log(LogLevel.Warning, Arg.Any<EventId>(), Arg.Any<Arg.AnyType>(), Arg.Any<Exception?>(), Arg.Any<Func<Arg.AnyType, Exception?, string>>());

    [Fact]
    public async Task TryInsert_WhenTheKeyIsFree_InsertsTheAutoLockRow()
    {
        (await _repository.TryInsertAutoLockAsync(Content, Editor, "c1", Now)).Should().BeTrue();

        await _database.Received(1).InsertAsync(Arg.Is<AutoLockRow>(row =>
            row.ContentKey == Content && row.UserKey == Editor && row.LockedAtDate == Now &&
            row.IsAutoLock && row.AutoLockConnectionId == "c1" && row.AutoLockLastActivity == Now));
    }

    [Fact]
    public async Task TryInsert_WhenAnotherAcquirerInsertedTheKeyFirst_ReturnsFalse()
    {
        _database.InsertAsync(Arg.Any<AutoLockRow>()).ThrowsAsync(new DuplicateKeyException());
        _database.SingleOrDefaultByIdAsync<ContentLocks>(Content).Returns(new ContentLocks { ContentKey = Content, UserKey = Guid.NewGuid() });

        (await _repository.TryInsertAutoLockAsync(Content, Editor, "c1", Now)).Should().BeFalse();
    }

    [Fact]
    public async Task TryInsert_WhenInsertFailsWithoutAnExistingLock_Rethrows()
    {
        _database.InsertAsync(Arg.Any<AutoLockRow>()).ThrowsAsync(new DuplicateKeyException());

        var act = () => _repository.TryInsertAutoLockAsync(Content, Editor, "c1", Now);

        await act.Should().ThrowAsync<DuplicateKeyException>();
    }

    [Fact]
    public async Task HasAutoLockColumns_BeforeTheMigration_IsFalseAndWarnsOnce()
    {
        using var legacy = new SqliteContentLocks(autoLockColumns: false);
        var logger = Substitute.For<ILogger<AutoLockRepository>>();
        var repository = Repository(legacy.ScopeProvider, logger);

        (await repository.HasAutoLockColumnsAsync()).Should().BeFalse();
        _now = _now.AddMinutes(5);
        (await repository.HasAutoLockColumnsAsync()).Should().BeFalse();

        ReceivedWarnings(logger, 1);
    }

    [Fact]
    public async Task HasAutoLockColumns_WhileAutoLockIsDisabled_DoesNotWarn()
    {
        _options.AutoLock.Enable = false;
        var logger = Substitute.For<ILogger<AutoLockRepository>>();
        var repository = Repository(new ControlledSchema(), logger);

        (await repository.HasAutoLockColumnsAsync()).Should().BeFalse();
        ReceivedWarnings(logger, 0);

        _options.AutoLock.Enable = true;
        _now = _now.AddMinutes(1);
        (await repository.HasAutoLockColumnsAsync()).Should().BeFalse();
        ReceivedWarnings(logger, 1);
    }

    [Fact]
    public async Task RecheckRequest_DuringAnInFlightCheck_IsNotLost()
    {
        var schema = new ControlledSchema();
        var repository = Repository(schema);
        schema.Gate.Reset();
        var inFlight = Task.Run(() => repository.HasAutoLockColumnsAsync());
        (await schema.Started.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();

        schema.HasColumns = true;
        repository.RecheckAutoLockColumns();
        schema.Gate.Set();

        (await inFlight).Should().BeFalse();
        (await repository.HasAutoLockColumnsAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task ConcurrentFirstChecks_ReadTheSchemaOnceAndWarnOnce()
    {
        var schema = new ControlledSchema();
        var logger = Substitute.For<ILogger<AutoLockRepository>>();
        var repository = Repository(schema, logger);
        schema.Gate.Reset();
        var first = Task.Run(() => repository.HasAutoLockColumnsAsync());
        (await schema.Started.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();

        var second = Task.Run(() => repository.HasAutoLockColumnsAsync());
        await Task.Delay(200);
        schema.Gate.Set();

        (await first).Should().BeFalse();
        (await second).Should().BeFalse();
        schema.Reads.Should().Be(1);
        ReceivedWarnings(logger, 1);
    }

    [Fact]
    public async Task HasAutoLockColumns_AfterTheMigrationAddsThem_BecomesTrueWithoutARestart()
    {
        using var legacy = new SqliteContentLocks(autoLockColumns: false);
        var repository = Repository(legacy.ScopeProvider);
        (await repository.HasAutoLockColumnsAsync()).Should().BeFalse();

        legacy.AddAutoLockColumns();
        _now = _now.AddMinutes(1);

        (await repository.HasAutoLockColumnsAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task HasAutoLockColumns_AfterARecheckRequest_SeesTheNewColumnsImmediately()
    {
        using var legacy = new SqliteContentLocks(autoLockColumns: false);
        var repository = Repository(legacy.ScopeProvider);
        (await repository.HasAutoLockColumnsAsync()).Should().BeFalse();
        legacy.AddAutoLockColumns();
        (await repository.HasAutoLockColumnsAsync()).Should().BeFalse();

        repository.RecheckAutoLockColumns();

        (await repository.HasAutoLockColumnsAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task ClearAutoLock_TurnsOnlyTheHoldersAutoLockIntoAManualLock()
    {
        using var database = new SqliteContentLocks();
        var other = Guid.NewGuid();
        database.Insert(new AutoLockRow { ContentKey = Content, UserKey = Editor, LockedAtDate = Now, IsAutoLock = true, AutoLockConnectionId = "c1", AutoLockLastActivity = Now });
        database.Insert(new AutoLockRow { ContentKey = other, UserKey = Guid.NewGuid(), LockedAtDate = Now, IsAutoLock = true, AutoLockConnectionId = "c2", AutoLockLastActivity = Now });

        await Repository(database.ScopeProvider).ClearAutoLockAsync(Content, Editor);

        database.AutoLockRows().Should().ContainSingle(row => row.ContentKey == Content && !row.IsAutoLock && row.AutoLockConnectionId == null && row.AutoLockLastActivity == null);
        database.AutoLockRows().Should().ContainSingle(row => row.ContentKey == other && row.IsAutoLock);
    }

    private sealed class DuplicateKeyException : DbException;

    private sealed class ControlledSchema
    {
        private int _reads;

        public SemaphoreSlim Started { get; } = new(0);

        public ManualResetEventSlim Gate { get; } = new(true);

        public bool HasColumns { get; set; }

        public int Reads => _reads;

        public IEnumerable<ColumnInfo> Read()
        {
            var hasColumns = HasColumns;
            Interlocked.Increment(ref _reads);
            Started.Release();
            Gate.Wait(TimeSpan.FromSeconds(10));
            return hasColumns
                ? [new ColumnInfo(ContentLocks.TableName, "IsAutoLock", 4, false, "INTEGER"), new ColumnInfo(ContentLocks.TableName, "AutoLockConnectionId", 5, true, "TEXT"), new ColumnInfo(ContentLocks.TableName, "AutoLockLastActivity", 6, true, "TEXT")]
                : [new ColumnInfo(ContentLocks.TableName, "ContentKey", 1, false, "TEXT")];
        }
    }
}
