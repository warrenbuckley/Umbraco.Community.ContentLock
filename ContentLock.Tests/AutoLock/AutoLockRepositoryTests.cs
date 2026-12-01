using System.Data.Common;
using ContentLock.AutoLock;
using ContentLock.Models.Database;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Umbraco.Cms.Infrastructure.Persistence;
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
    private readonly AutoLockRepository _repository;
    private DateTimeOffset _now = new(Now);

    public AutoLockRepositoryTests()
    {
        var scope = Substitute.For<IScope>();
        scope.Database.Returns(_database);
        var scopeProvider = Substitute.For<IScopeProvider>();
        scopeProvider.CreateScope(default, default, default, default, default, default, default).ReturnsForAnyArgs(scope);
        _time.GetUtcNow().Returns(_ => _now);
        _repository = new AutoLockRepository(scopeProvider, _time, NullLogger<AutoLockRepository>.Instance);
    }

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
        var repository = new AutoLockRepository(legacy.ScopeProvider, _time, logger);

        (await repository.HasAutoLockColumnsAsync()).Should().BeFalse();
        _now = _now.AddMinutes(5);
        (await repository.HasAutoLockColumnsAsync()).Should().BeFalse();

        logger.Received(1).Log(LogLevel.Warning, Arg.Any<EventId>(), Arg.Any<Arg.AnyType>(), Arg.Any<Exception?>(), Arg.Any<Func<Arg.AnyType, Exception?, string>>());
    }

    [Fact]
    public async Task HasAutoLockColumns_AfterTheMigrationAddsThem_BecomesTrueWithoutARestart()
    {
        using var legacy = new SqliteContentLocks(autoLockColumns: false);
        var repository = new AutoLockRepository(legacy.ScopeProvider, _time, NullLogger<AutoLockRepository>.Instance);
        (await repository.HasAutoLockColumnsAsync()).Should().BeFalse();

        legacy.AddAutoLockColumns();
        _now = _now.AddMinutes(1);

        (await repository.HasAutoLockColumnsAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task HasAutoLockColumns_AfterARecheckRequest_SeesTheNewColumnsImmediately()
    {
        using var legacy = new SqliteContentLocks(autoLockColumns: false);
        var repository = new AutoLockRepository(legacy.ScopeProvider, _time, NullLogger<AutoLockRepository>.Instance);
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

        await new AutoLockRepository(database.ScopeProvider, _time, NullLogger<AutoLockRepository>.Instance).ClearAutoLockAsync(Content, Editor);

        database.AutoLockRows().Should().ContainSingle(row => row.ContentKey == Content && !row.IsAutoLock && row.AutoLockConnectionId == null && row.AutoLockLastActivity == null);
        database.AutoLockRows().Should().ContainSingle(row => row.ContentKey == other && row.IsAutoLock);
    }

    private sealed class DuplicateKeyException : DbException;
}
