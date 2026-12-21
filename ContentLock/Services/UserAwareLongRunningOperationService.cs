using ContentLock.Interfaces;
using ContentLock.SignalR;

using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Services.OperationStatus;

namespace ContentLock.Services;

/// <summary>
/// Wraps Umbraco's <see cref="ILongRunningOperationService"/> to remember which backoffice user started a background
/// operation, and to tell them about locked pages it had to skip.
/// </summary>
/// <remarks>
/// Umbraco runs "publish with descendants" in the background with no HTTP request, and deliberately stops the caller's
/// context flowing into it. Without this, it looks the same as code with no signed-in user, which locks don't block.
/// </remarks>
internal sealed class UserAwareLongRunningOperationService : ILongRunningOperationService
{
    private readonly ILongRunningOperationService _inner;
    private readonly IBackOfficeSecurityAccessor _backOfficeSecurityAccessor;
    private readonly IHubContext<ContentLockHub, IContentLockHubEvents> _contentLockHubContext;
    private readonly ILogger<UserAwareLongRunningOperationService> _logger;

    public UserAwareLongRunningOperationService(
        ILongRunningOperationService inner,
        IBackOfficeSecurityAccessor backOfficeSecurityAccessor,
        IHubContext<ContentLockHub, IContentLockHubEvents> contentLockHubContext,
        ILogger<UserAwareLongRunningOperationService> logger)
    {
        _inner = inner;
        _backOfficeSecurityAccessor = backOfficeSecurityAccessor;
        _contentLockHubContext = contentLockHubContext;
        _logger = logger;
    }

    public Task<Attempt<Guid, LongRunningOperationEnqueueStatus>> RunAsync(
        string type, Func<CancellationToken, Task> operation, bool allowConcurrentExecution = false, bool runInBackground = true)
    {
        if (runInBackground is false || CurrentUserKey() is not { } userKey)
        {
            return _inner.RunAsync(type, operation, allowConcurrentExecution, runInBackground);
        }

        return _inner.RunAsync(
            type,
            cancellationToken => RunAsUserAsync(userKey, async () =>
            {
                await operation(cancellationToken);
                return true;
            }),
            allowConcurrentExecution,
            runInBackground);
    }

    public Task<Attempt<Guid, LongRunningOperationEnqueueStatus>> RunAsync<T>(
        string type, Func<CancellationToken, Task<T>> operation, bool allowConcurrentExecution = false, bool runInBackground = true)
    {
        if (runInBackground is false || CurrentUserKey() is not { } userKey)
        {
            return _inner.RunAsync(type, operation, allowConcurrentExecution, runInBackground);
        }

        return _inner.RunAsync<T>(
            type,
            cancellationToken => RunAsUserAsync(userKey, () => operation(cancellationToken)),
            allowConcurrentExecution,
            runInBackground);
    }

    public Task<LongRunningOperationStatus?> GetStatusAsync(Guid operationId) => _inner.GetStatusAsync(operationId);

    public Task<PagedModel<LongRunningOperation>> GetByTypeAsync(
        string type, int skip, int take, LongRunningOperationStatus[]? statuses = null)
        => _inner.GetByTypeAsync(type, skip, take, statuses);

    public Task<Attempt<TResult?, LongRunningOperationResultStatus>> GetResultAsync<TResult>(Guid operationId)
        => _inner.GetResultAsync<TResult>(operationId);

    private Guid? CurrentUserKey() => _backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Key;

    private async Task<T> RunAsUserAsync<T>(Guid userKey, Func<Task<T>> operation)
    {
        // Set inside an async method, so it's gone again once the operation finishes
        var userOperation = new BackgroundOperationContext.UserOperation(userKey);
        BackgroundOperationContext.CurrentUserOperation = userOperation;

        try
        {
            return await operation();
        }
        finally
        {
            await ReportBlockedPagesAsync(userOperation);
        }
    }

    private async Task ReportBlockedPagesAsync(BackgroundOperationContext.UserOperation operation)
    {
        if (operation.BlockedBy.Count == 0
            || ContentLockHub.ConnectedUsers.TryGetValue(operation.UserKey, out var connections) is false)
        {
            return;
        }

        try
        {
            await _contentLockHubContext.Clients.Clients([.. connections])
                .ReceiveSkippedLockedPages(operation.BlockedBy.DistinctBy(x => x.Key).ToList());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not tell user {UserKey} which locked pages were skipped", operation.UserKey);
        }
    }
}
