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

            var lockInfo = await _contentLockService.GetLockInfoAsync(key, userKey.Value);
            if (lockInfo.IsLocked && userKey != lockInfo.LockedByKey)
            {
                return AlreadyLocked();
            }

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

            var lockInfo = await _contentLockService.GetLockInfoAsync(key, userKey.Value);

            var hasUnlockPermission = _backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.HasContentUnlockPermission();

            if (userKey != lockInfo.LockedByKey && hasUnlockPermission is false)
            {
                return BadRequest(new ProblemDetailsBuilder()
                    .WithTitle(_localizedTextService.Localize("contentLockResponseTitles", "unauthorized", cultureInfo))
                    .WithDetail(_localizedTextService.Localize("contentLockResponseDetails", "deniedUnlock", cultureInfo))
                    .Build());
            }

            await _contentLockService.UnlockContentAsync(key, userKey.Value);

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

            if (hasUnlockPermission is false)
            {
                return BadRequest(new ProblemDetailsBuilder()
                    .WithTitle(_localizedTextService.Localize("contentLockResponseTitles", "invalidPermission", cultureInfo))
                    .WithDetail(_localizedTextService.Localize("contentLockResponseDetails", "deniedBulkUnlock", cultureInfo))
                    .Build());
            }

            var userKey = _backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Key;

            foreach (var contentKey in keys)
            {
                await _contentLockService.UnlockContentAsync(contentKey, userKey.Value);
            }

            await _contentLockHubContext.Clients.All.RemoveLocksToClients(keys);

            return Ok();
        }
    }
}
