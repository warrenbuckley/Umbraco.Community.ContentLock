using Asp.Versioning;
using ContentLock.Interfaces;
using ContentLock.Models;
using ContentLock.Models.Backoffice;
using ContentLock.SignalR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Umbraco.Cms.Api.Common.Builders;
using Umbraco.Cms.Core.Security;


namespace ContentLock.Controllers
{
    /// <summary>
    /// Backoffice API for locking and unlocking pages.
    /// </summary>
    /// <remarks>
    /// The lock rules live in <see cref="IContentLockService"/>; this controller only maps their results to HTTP
    /// responses and tells connected backoffice users about changes over SignalR.
    /// Errors are ProblemDetails with a <c>type</c> from <see cref="Constants.ProblemTypes"/>: the backoffice shows a
    /// localized message for each type, and <c>title</c>/<c>detail</c> are the English fallback for other API callers.
    /// </remarks>
    [ApiVersion("1.0")]
    [ApiExplorerSettings(GroupName = "Content Lock")]
    public class ContentLockApiController : ContentLockApiControllerBase
    {
        private readonly IBackOfficeSecurityAccessor _backOfficeSecurityAccessor;
        private readonly IContentLockService _contentLockService;
        private readonly IHubContext<ContentLockHub, IContentLockHubEvents> _contentLockHubContext;

        public ContentLockApiController(
            IBackOfficeSecurityAccessor backOfficeSecurityAccessor,
            IContentLockService contentLockService,
            IHubContext<ContentLockHub, IContentLockHubEvents> contentLockHubContext)
        {
            _backOfficeSecurityAccessor = backOfficeSecurityAccessor;
            _contentLockService = contentLockService;
            _contentLockHubContext = contentLockHubContext;
        }

        private Guid? CurrentUserKey => _backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Key;

        [ProducesResponseType(typeof(LockContentResponseModel), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
        [HttpGet("Lock/{key:guid}")]
        public async Task<IActionResult> LockContentAsync(Guid key)
        {
            if (CurrentUserKey is not { } userKey)
            {
                return Unauthorized();
            }

            var result = await _contentLockService.TryLockContentAsync(key, userKey);

            switch (result.Outcome)
            {
                case LockContentOutcome.AlreadyLockedByAnotherUser:
                    return BadRequest(new ProblemDetailsBuilder()
                        .WithType(Constants.ProblemTypes.AlreadyLocked)
                        .WithTitle("Page already locked")
                        .WithDetail($"This page is already locked by {result.ExistingLock!.LockedByName}, so you can't lock it.")
                        .WithExtension("lockedBy", result.ExistingLock.LockedByName ?? string.Empty)
                        .Build());

                case LockContentOutcome.NotAllowed:
                    return BadRequest(new ProblemDetailsBuilder()
                        .WithType(Constants.ProblemTypes.LockDenied)
                        .WithTitle("Can't lock page")
                        .WithDetail("You don't have permission to lock pages. Ask an administrator to give your user group the Lock permission.")
                        .Build());

                case LockContentOutcome.LockLimitReached:
                    return BadRequest(new ProblemDetailsBuilder()
                        .WithType(Constants.ProblemTypes.LockLimitReached)
                        .WithTitle("Lock limit reached")
                        .WithDetail($"You can lock up to {result.MaxLocksPerUser} pages at a time. Unlock one of your pages before locking another.")
                        .WithExtension("maxLocksPerUser", result.MaxLocksPerUser)
                        .Build());
            }

            // Use SignalR to tell ALL clients about released locks and the new lock,
            // so the underlying observable object with the count & array can be updated
            if (result.ReleasedLocks.Count > 0)
            {
                await _contentLockHubContext.Clients.All.RemoveLocksToClients(result.ReleasedLocks.Select(x => x.Key));
            }
            await _contentLockHubContext.Clients.All.AddLockToClients(result.Lock!);

            return Ok(LockContentResponseModel.From(result.Lock!, result.ReleasedLocks));
        }

        [HttpGet("Unlock/{key:guid}")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> UnlockContentAsync(Guid key)
        {
            if (CurrentUserKey is not { } userKey)
            {
                return Unauthorized();
            }

            var result = await _contentLockService.TryUnlockContentAsync(key, userKey);

            switch (result.Outcome)
            {
                case UnlockContentOutcome.NotLocked:
                    return BadRequest(new ProblemDetailsBuilder()
                        .WithType(Constants.ProblemTypes.NotLocked)
                        .WithTitle("Page not locked")
                        .WithDetail("This page isn't locked, so there is nothing to unlock.")
                        .Build());

                case UnlockContentOutcome.NotAllowed:
                    return BadRequest(new ProblemDetailsBuilder()
                        .WithType(Constants.ProblemTypes.UnlockDenied)
                        .WithTitle("Can't unlock page")
                        .WithDetail($"This page is locked by {result.ExistingLock!.LockedByName}. Only they, or a user with the Unlocker permission, can unlock it.")
                        .WithExtension("lockedBy", result.ExistingLock.LockedByName ?? string.Empty)
                        .Build());
            }

            // Use SignalR to send out to ALL clients that a single node has been unlocked
            // Then the underlying observable object with the count & array can be updated
            await _contentLockHubContext.Clients.All.RemoveLockToClients(key);

            return Ok();
        }

        [HttpPost("BulkUnlock")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> BulkUnlockAsync(IEnumerable<Guid> keys)
        {
            if (CurrentUserKey is not { } userKey)
            {
                return Unauthorized();
            }

            var result = await _contentLockService.TryBulkUnlockAsync(keys, userKey);

            if (result.Outcome == BulkUnlockOutcome.NotAllowed)
            {
                return BadRequest(new ProblemDetailsBuilder()
                    .WithType(Constants.ProblemTypes.BulkUnlockDenied)
                    .WithTitle("Can't unlock pages")
                    .WithDetail("You need the Unlocker permission to unlock pages from the dashboard.")
                    .Build());
            }

            // Use SignalR to send out to ALL clients which nodes have been unlocked
            // (only the ones that were actually locked)
            if (result.UnlockedKeys.Count > 0)
            {
                await _contentLockHubContext.Clients.All.RemoveLocksToClients(result.UnlockedKeys);
            }

            return Ok();
        }
    }
}
