using ContentLock.E2E.Configuration;
using ContentLock.Interfaces;
using ContentLock.Models.Database;
using ContentLock.SignalR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Umbraco.Cms.Infrastructure.Scoping;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Cms.Web.Common.Routing;

namespace ContentLock.E2E.Controllers
{
    [ApiController]
    [BackOfficeRoute("contentlock-e2e/api")]
    [AllowAnonymous] // E2E-only endpoint — no auth needed; not shipped in the main package
    public class TestController : ControllerBase
    {
        private readonly IScopeProvider _scopeProvider;
        private readonly IHubContext<ContentLockHub, IContentLockHubEvents> _contentLockHubContext;
        private readonly E2EConfigurationProvider _e2eConfiguration;

        public TestController(IScopeProvider scopeProvider,
             IHubContext<ContentLockHub, IContentLockHubEvents> contentLockHubContext,
             E2EConfigurationProvider e2eConfiguration)
        {
            _scopeProvider = scopeProvider;
            _contentLockHubContext = contentLockHubContext;
            _e2eConfiguration = e2eConfiguration;
        }

        /// <summary>
        /// Overrides ContentLock settings at runtime, e.g.
        /// <c>options?LockLimit:MaxLocksPerUser=2&amp;LockLimit:WhenLimitReached=Reject</c>.
        /// Keys are relative to the <c>ContentLock</c> section. Applied through IOptionsMonitor, no restart.
        /// </summary>
        [HttpGet("options")]
        public IActionResult SetOptions()
        {
            _e2eConfiguration.SetValues(Request.Query.Select(q =>
                new KeyValuePair<string, string?>($"ContentLock:{q.Key}", q.Value.ToString())));
            return Ok();
        }

        /// <summary>Removes every override set through <see cref="SetOptions"/>.</summary>
        [HttpGet("options/reset")]
        public IActionResult ResetOptions()
        {
            _e2eConfiguration.Clear();
            return Ok();
        }

        [HttpGet("reset")]
        public async Task<IActionResult> ResetContentLocksAsync()
        {
            using (var scope = _scopeProvider.CreateScope(autoComplete: true))
            {
                await scope.Database.DeleteMany<ContentLocks>().ExecuteAsync();
            }

            // Use SignalR to send out to ALL clients so they can remove all locks
            // Then the underlying observable object with the count & array can be updated
            await _contentLockHubContext.Clients.All.RemoveAllLocksToClients();

            return Ok();
        }
    }
}
