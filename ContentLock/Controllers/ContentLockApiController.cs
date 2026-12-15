using System.Globalization;
using Asp.Versioning;
using ContentLock.Extensions;
using ContentLock.Interfaces;
using ContentLock.Models.Backoffice;
using ContentLock.Options;
using ContentLock.Services;
using ContentLock.SignalR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Api.Common.Builders;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;


namespace ContentLock.Controllers
{
    [ApiVersion("1.0")]
    [ApiExplorerSettings(GroupName = "Content Lock")]
    public class ContentLockApiController : ContentLockApiControllerBase
    {
        private readonly IBackOfficeSecurityAccessor _backOfficeSecurityAccessor;
        private readonly IContentLockService _contentLockService;
        private readonly ILocalizedTextService _localizedTextService;
        private readonly IHubContext<ContentLockHub, IContentLockHubEvents> _contentLockHubContext;
        private readonly IOptionsMonitor<ContentLockOptions> _options;

        public ContentLockApiController(
            IBackOfficeSecurityAccessor backOfficeSecurityAccessor,
            IContentLockService contentLockService,
            ILocalizedTextService localizedTextService,
            IHubContext<ContentLockHub, IContentLockHubEvents> contentLockHubContext,
            IOptionsMonitor<ContentLockOptions> options)
        {
            _backOfficeSecurityAccessor = backOfficeSecurityAccessor;
            _contentLockService = contentLockService;
            _localizedTextService = localizedTextService;
            _contentLockHubContext = contentLockHubContext;
            _options = options;
        }

        [ProducesResponseType(typeof(LockContentResponseModel), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
        [HttpGet("Lock/{key:guid}")]
        public async Task<IActionResult> LockContentAsync(Guid key)
        {
            var userKey = _backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Key;
            var userLang = _backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Language ?? "en";
            var cultureInfo = new CultureInfo(userLang);
    
            // Get current info for lock
            var lockInfo = await _contentLockService.GetLockInfoAsync(key, userKey.Value);

            if(lockInfo.IsLocked && userKey != lockInfo.LockedByKey)
            {
                return BadRequest(new ProblemDetailsBuilder()
                    .WithTitle(_localizedTextService.Localize("contentLockResponseTitles", "unauthorized", cultureInfo))
                    .WithDetail(_localizedTextService.Localize("contentLockResponseDetails", "contentAlreadyLocked", cultureInfo))
                    .Build());
            }

            // Enforce ContentLock:LockLimit (only read the overview when a limit is set)
            var releasedLocks = new List<ContentLockOverviewItem>();
            var lockLimit = _options.CurrentValue.LockLimit;
            if (lockLimit.MaxLocksPerUser > 0)
            {
                var overview = await _contentLockService.GetLockOverviewAsync();
                var decision = LockLimitPolicy.Evaluate(overview.Items, userKey.Value, key, lockLimit);

                if (decision.Allowed is false)
                {
                    // The backoffice shows a localized message for this Type; Title/Detail are the English fallback
                    return BadRequest(new ProblemDetailsBuilder()
                        .WithType(Constants.ProblemTypes.LockLimitReached)
                        .WithTitle("Lock limit reached")
                        .WithDetail($"You can lock up to {lockLimit.MaxLocksPerUser} pages at a time. Unlock one of your pages before locking another.")
                        .WithExtension("maxLocksPerUser", lockLimit.MaxLocksPerUser)
                        .Build());
                }

                foreach (var lockToRelease in decision.LocksToRelease)
                {
                    await _contentLockService.UnlockContentAsync(lockToRelease.Key, userKey.Value);
                    releasedLocks.Add(lockToRelease);
                }

                if (releasedLocks.Count > 0)
                {
                    await _contentLockHubContext.Clients.All.RemoveLocksToClients(releasedLocks.Select(x => x.Key));
                }
            }

            // Perform lock
            var lockedContentInfo = await _contentLockService.LockContentAsync(key, userKey.Value);

            // Use SignalR to send out to ALL clients that node has been locked
            // Then the underlying observable object with the count & array can be updated
            await _contentLockHubContext.Clients.All.AddLockToClients(lockedContentInfo);

            return Ok(LockContentResponseModel.From(lockedContentInfo, releasedLocks));
        }

        [HttpGet("Unlock/{key:guid}")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> UnlockContentAsync(Guid key)
        {
            var currentUser = _backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser;
            var userKey = currentUser?.Key;
            var userLang = currentUser?.Language ?? "en";
            var cultureInfo = new CultureInfo(userLang);

            // Get current info for lock
            var lockInfo = await _contentLockService.GetLockInfoAsync(key, userKey.Value);

            // Look for current user granular permissions
            var hasUnlockPermission = _backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.HasContentUnlockPermission();

            // Ensure the requesting user here is the same as the one who locked it
            if (userKey != lockInfo.LockedByKey && hasUnlockPermission is false)
            {
                return BadRequest(new ProblemDetailsBuilder()
                    .WithTitle(_localizedTextService.Localize("contentLockResponseTitles", "unauthorized", cultureInfo))
                    .WithDetail(_localizedTextService.Localize("contentLockResponseDetails", "deniedUnlock", cultureInfo))
                    .Build());
            }

            await _contentLockService.UnlockContentAsync(key, userKey.Value);

            // Use SignalR to send out to ALL clients that a single node has been unlocked
            // Then the underlying observable object with the count & array can be updated
            await _contentLockHubContext.Clients.All.RemoveLockToClients(key);

            return Ok($"Unlocked content with key {key}");
        }

        [HttpPost("BulkUnlock")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> BulkUnlockAsync(IEnumerable<Guid> keys)
        {
            var hasUnlockPermission = _backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.HasContentUnlockPermission();
            var userLang = _backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Language ?? "en";
            var cultureInfo = new CultureInfo(userLang);

            // Only users with the 'ContentLock.Unlocker' permission can BULK unlock content
            if (hasUnlockPermission is false)
            {
                return BadRequest(new ProblemDetailsBuilder()
                    .WithTitle(_localizedTextService.Localize("contentLockResponseTitles", "invalidPermission", cultureInfo))
                    .WithDetail(_localizedTextService.Localize("contentLockResponseDetails", "deniedBulkUnlock", cultureInfo))
                    .Build());
            }

            var userKey = _backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Key;

            // For each item posted to bulk unlock
            foreach (var contentKey in keys)
            {
                // Call unlock on service
                await _contentLockService.UnlockContentAsync(contentKey, userKey.Value);
            }

            // Use SignalR to send out to ALL clients that many node/s has been unlocked
            // Then the underlying observable object with the count & array can be updated
            await _contentLockHubContext.Clients.All.RemoveLocksToClients(keys);

            return Ok();
        }
    }
}
