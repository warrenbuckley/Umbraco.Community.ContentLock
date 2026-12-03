using System.Data.Common;

using ContentLock.Models.Database;
using ContentLock.Options;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using NPoco;

using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Infrastructure.Scoping;
using Umbraco.Extensions;

namespace ContentLock.AutoLock;

public class AutoLockRepository(IScopeProvider scopeProvider, TimeProvider timeProvider, IOptionsMonitor<ContentLockOptions> options, ILogger<AutoLockRepository> logger) : IAutoLockRepository
{
    private static readonly string[] AutoLockColumns = ["IsAutoLock", "AutoLockConnectionId", "AutoLockLastActivity"];
    private readonly SemaphoreSlim _check = new(1, 1);
    private volatile bool _hasAutoLockColumns;
    private bool _warned;
    private DateTimeOffset _recheckAt = DateTimeOffset.MinValue;
    private int _recheckRequests;
    private int _checkedRequests;

    public async Task<bool> HasAutoLockColumnsAsync()
    {
        if (_hasAutoLockColumns)
        {
            return true;
        }

        await _check.WaitAsync();
        try
        {
            var requests = Volatile.Read(ref _recheckRequests);
            if (_hasAutoLockColumns || (requests == _checkedRequests && timeProvider.GetUtcNow() < _recheckAt))
            {
                return _hasAutoLockColumns;
            }

            using var scope = scopeProvider.CreateScope(autoComplete: true);
            var columns = scope.SqlContext.SqlSyntax.GetColumnsInSchema(scope.Database)
                .Where(column => string.Equals(column.TableName, ContentLocks.TableName, StringComparison.OrdinalIgnoreCase))
                .Select(column => column.ColumnName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            _hasAutoLockColumns = AutoLockColumns.All(columns.Contains);

            if (_hasAutoLockColumns is false)
            {
                _checkedRequests = requests;
                _recheckAt = timeProvider.GetUtcNow().AddMinutes(1);
                if (_warned is false && options.CurrentValue.AutoLock.Enable)
                {
                    _warned = true;
                    logger.LogWarning("Auto Lock is off until the pending Umbraco.Community.ContentLock package migration has run");
                }
            }

            return _hasAutoLockColumns;
        }
        finally
        {
            _check.Release();
        }
    }

    // A counter, not a flag: a check already in flight must not swallow a recheck request
    public void RecheckAutoLockColumns() => Interlocked.Increment(ref _recheckRequests);

    public async Task<bool> TryInsertAutoLockAsync(Guid contentKey, Guid userKey, string? connectionId, DateTime utcNow)
    {
        try
        {
            using var scope = scopeProvider.CreateScope(autoComplete: true);
            await scope.Database.InsertAsync(new AutoLockRow
            {
                ContentKey = contentKey,
                UserKey = userKey,
                LockedAtDate = utcNow,
                IsAutoLock = true,
                AutoLockConnectionId = connectionId,
                AutoLockLastActivity = utcNow,
            });
            return true;
        }
        catch (DbException)
        {
            using var scope = scopeProvider.CreateScope(autoComplete: true);
            if (await scope.Database.SingleOrDefaultByIdAsync<ContentLocks>(contentKey) is not null)
            {
                return false;
            }

            throw;
        }
    }

    public Task MarkAutoLockAsync(Guid contentKey, Guid userKey, string? connectionId, DateTime utcNow)
        => ExecuteAsync(sql => sql
            .Update<AutoLockRow>(u => u
                .Set(x => x.IsAutoLock, true)
                .Set(x => x.AutoLockConnectionId, connectionId)
                .Set(x => x.AutoLockLastActivity, utcNow))
            .Where<AutoLockRow>(x => x.ContentKey == contentKey && x.UserKey == userKey));

    public async Task<bool> TouchAsync(Guid contentKey, Guid userKey, string? connectionId, DateTime utcNow)
        => await ExecuteAsync(sql => sql
            .Update<AutoLockRow>(u => u
                .Set(x => x.AutoLockConnectionId, connectionId)
                .Set(x => x.AutoLockLastActivity, utcNow))
            .Where<AutoLockRow>(x => x.ContentKey == contentKey && x.UserKey == userKey && x.IsAutoLock == true)) > 0;

    public async Task<bool> TryClaimReleaseAsync(Guid contentKey, Guid userKey)
        => await ExecuteAsync(sql => sql
            .Update<AutoLockRow>(u => u.Set(x => x.IsAutoLock, false))
            .Where<AutoLockRow>(x => x.ContentKey == contentKey && x.UserKey == userKey && x.IsAutoLock == true)) > 0;

    public Task ClearAutoLockAsync(Guid contentKey, Guid userKey)
        => ExecuteAsync(sql => sql
            .Update<AutoLockRow>(u => u
                .Set(x => x.IsAutoLock, false)
                .Set(x => x.AutoLockConnectionId, null)
                .Set(x => x.AutoLockLastActivity, null))
            .Where<AutoLockRow>(x => x.ContentKey == contentKey && x.UserKey == userKey && x.IsAutoLock == true));

    public Task<IReadOnlyList<AutoLockHolder>> GetByConnectionAsync(string connectionId)
        => FetchAsync(sql => sql.Where<AutoLockRow>(x => x.IsAutoLock == true && x.AutoLockConnectionId == connectionId));

    public Task<IReadOnlyList<AutoLockHolder>> GetInactiveAsync(DateTime cutoffUtc)
        => FetchAsync(sql => sql.Where<AutoLockRow>(x => x.IsAutoLock == true && x.AutoLockLastActivity < cutoffUtc));

    private async Task<int> ExecuteAsync(Func<Sql<ISqlContext>, Sql<ISqlContext>> build)
    {
        using var scope = scopeProvider.CreateScope(autoComplete: true);
        return await scope.Database.ExecuteAsync(build(scope.SqlContext.Sql()));
    }

    private async Task<IReadOnlyList<AutoLockHolder>> FetchAsync(Func<Sql<ISqlContext>, Sql<ISqlContext>> where)
    {
        using var scope = scopeProvider.CreateScope(autoComplete: true);
        var rows = await scope.Database.FetchAsync<AutoLockRow>(where(scope.SqlContext.Sql().SelectAll().From<AutoLockRow>()));
        return [.. rows.Select(r => new AutoLockHolder(r.ContentKey, r.UserKey))];
    }
}
