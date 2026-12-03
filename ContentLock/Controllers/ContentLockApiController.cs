using System.Globalization;
using Asp.Versioning;
using ContentLock.Exceptions;
using ContentLock.Extensions;
using ContentLock.Interfaces;
using ContentLock.Models.Backoffice;
using ContentLock.SignalR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Umbraco.Cms.Api.Common.Builders;
using Umbraco.Cms.Core.Actions;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Security.Authorization;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Extensions;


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
        private readonly IAuthorizationService _authorizationService;

        public ContentLockApiController(
            IBackOfficeSecurityAccessor backOfficeSecurityAccessor,
            IContentLockService contentLockService,
            ILocalizedTextService localizedTextService,
            IHubContext<ContentLockHub, IContentLockHubEvents> contentLockHubContext,
            IAuthorizationService authorizationService)
        {
            _backOfficeSecurityAccessor = backOfficeSecurityAccessor;
            _contentLockService = contentLockService;
            _localizedTextService = localizedTextService;
            _contentLockHubContext = contentLockHubContext;
            _authorizationService = authorizationService;
        }

        [ProducesResponseType(typeof(ContentLockOverviewItem),StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
        [HttpGet("Lock/{key:guid}")]
        public async Task<IActionResult> LockContentAsync(Guid key)
        {
            var userKey = _backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Key;
            var userLang = _backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Language ?? "en";
            var cultureInfo = new CultureInfo(userLang);
    
            var authorization = await _authorizationService.AuthorizeResourceAsync(
                User,
                ContentPermissionResource.WithKeys(ActionUpdate.ActionLetter, key),
                AuthorizationPolicies.ContentPermissionByResource);
            if (!authorization.Succeeded)
            {
                return BadRequest(new ProblemDetailsBuilder()
                    .WithTitle(_localizedTextService.Localize("contentLockResponseTitles", "unauthorized", cultureInfo))
                    .WithDetail(_localizedTextService.Localize("contentLockResponseDetails", "deniedLock", cultureInfo))
                    .Build());
            }

            IActionResult AlreadyLocked() => BadRequest(new ProblemDetailsBuilder()
                .WithTitle(_localizedTextService.Localize("contentLockResponseTitles", "unauthorized", cultureInfo))
                .WithDetail(_localizedTextService.Localize("contentLockResponseDetails", "contentAlreadyLocked", cultureInfo))
                .Build());

            // Get current info for lock
            var lockInfo = await _contentLockService.GetLockInfoAsync(key, userKey.Value);
            if (lockInfo.IsLocked && userKey != lockInfo.LockedByKey)
            {
                return AlreadyLocked();
            }

            // Perform lock
            ContentLockOverviewItem lockedContentInfo;
            try
            {
                lockedContentInfo = await _contentLockService.LockContentAsync(key, userKey.Value);
            }
            catch (ContentAlreadyLockedException)
            {
                return AlreadyLocked();
            }
            catch (ContentNotFoundException)
            {
                return BadRequest(new ProblemDetailsBuilder()
                    .WithTitle(_localizedTextService.Localize("contentLockResponseTitles", "notFound", cultureInfo))
                    .WithDetail(_localizedTextService.Localize("contentLockResponseDetails", "contentNotFound", cultureInfo))
                    .Build());
            }

            // Use SignalR to send out to ALL clients that node has been locked
            // Then the underlying observable object with the count & array can be updated
            await _contentLockHubContext.Clients.All.AddLockToClients(lockedContentInfo);

            return Ok(lockedContentInfo);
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
