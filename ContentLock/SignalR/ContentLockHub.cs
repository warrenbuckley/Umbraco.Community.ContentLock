using System.Collections.Concurrent;
using ContentLock.AutoLock;
using ContentLock.Interfaces;
using ContentLock.Notifications;
using ContentLock.Options;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Umbraco.Cms.Core.Actions;
using Umbraco.Cms.Core.Collections;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Security.Authorization;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Extensions;

namespace ContentLock.SignalR;

[Authorize(Policy = AuthorizationPolicies.BackOfficeAccess)]
public class ContentLockHub : Hub<IContentLockHubEvents>
{
    private readonly IContentLockService _contentLockService;
    private readonly IAutoLockService _autoLockService;
    private readonly IAuthorizationService _authorizationService;
    private readonly IOptionsMonitor<ContentLockOptions> _options;
    private readonly IHubContext<ContentLockHub, IContentLockHubEvents> _hubContext;
    private readonly IEventAggregator _eventAggregator;
    private readonly IUserService _userService;
    private readonly ILogger<ContentLockHub> _logger;

    private static readonly ConcurrentDictionary<Guid, ConcurrentHashSet<string>> ConnectedUsers = new();

    // Stored in both directions (A→B and B→A) so either party can look up the other
    private static readonly ConcurrentDictionary<Guid, Guid> ActiveCalls = new();

    private static readonly ConcurrentDictionary<Guid, (Guid CalleeKey, CancellationTokenSource Cts)> _pendingRings = new();

    private static readonly ConcurrentDictionary<Guid, Guid> _pendingRingByCallee = new();

    // ActiveCalls cannot tell who initiated a call, so CallEndedNotification takes the caller from here
    internal static readonly ConcurrentDictionary<Guid, Guid> CallOriginator = new();

    public ContentLockHub(
        IContentLockService contentLockService,
        IAutoLockService autoLockService,
        IAuthorizationService authorizationService,
        IOptionsMonitor<ContentLockOptions> options,
        IHubContext<ContentLockHub, IContentLockHubEvents> hubContext,
        IEventAggregator eventAggregator,
        IUserService userService,
        ILogger<ContentLockHub> logger)
    {
        _contentLockService = contentLockService;
        _autoLockService = autoLockService;
        _authorizationService = authorizationService;
        _options = options;
        _hubContext = hubContext;
        _eventAggregator = eventAggregator;
        _userService = userService;
        _logger = logger;
    }

    internal async Task PublishCallInitiatedAsync(Guid callerUserKey, string callerUserName, Guid calleeUserKey)
    {
        var callee = await _userService.GetAsync(calleeUserKey);
        var calleeUserName = callee?.Name ?? "Unknown";

        try
        {
            await _eventAggregator.PublishAsync(
                new CallInitiatedNotification(callerUserKey, callerUserName, calleeUserKey, calleeUserName),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A CallInitiatedNotification handler threw an exception for a call from {callerUserKey} to {calleeUserKey}", callerUserKey, calleeUserKey);
        }
    }

    internal async Task PublishCallDeclinedAsync(Guid callerUserKey, Guid calleeUserKey, string calleeUserName)
    {
        var caller = await _userService.GetAsync(callerUserKey);
        var callerUserName = caller?.Name ?? "Unknown";

        try
        {
            await _eventAggregator.PublishAsync(
                new CallDeclinedNotification(callerUserKey, callerUserName, calleeUserKey, calleeUserName),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A CallDeclinedNotification handler threw an exception for a call from {callerUserKey} to {calleeUserKey}", callerUserKey, calleeUserKey);
        }
    }

    internal async Task PublishCallMissedAsync(Guid callerUserKey, string callerUserName, Guid calleeUserKey)
    {
        var callee = await _userService.GetAsync(calleeUserKey);
        var calleeUserName = callee?.Name ?? "Unknown";

        try
        {
            await _eventAggregator.PublishAsync(
                new CallMissedNotification(callerUserKey, callerUserName, calleeUserKey, calleeUserName),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A CallMissedNotification handler threw an exception for a call from {callerUserKey} to {calleeUserKey}", callerUserKey, calleeUserKey);
        }
    }

    internal async Task PublishCallEndedAsync(Guid userKeyA, Guid userKeyB)
    {
        CallOriginator.TryRemove(userKeyA, out var originatorForA);
        CallOriginator.TryRemove(userKeyB, out _);

        var callerUserKey = originatorForA == userKeyA ? userKeyA : userKeyB;
        var calleeUserKey = callerUserKey == userKeyA ? userKeyB : userKeyA;

        var caller = await _userService.GetAsync(callerUserKey);
        var callee = await _userService.GetAsync(calleeUserKey);
        var callerUserName = caller?.Name ?? "Unknown";
        var calleeUserName = callee?.Name ?? "Unknown";

        try
        {
            await _eventAggregator.PublishAsync(
                new CallEndedNotification(callerUserKey, callerUserName, calleeUserKey, calleeUserName),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A CallEndedNotification handler threw an exception for a call between {userKeyA} and {userKeyB}", userKeyA, userKeyB);
        }
    }

    public override async Task<Task> OnConnectedAsync()
    {
        await AddNewUserToListOfConnectedUsers();

        await GetLatestLockInfoForNewConnection();

        await GetCurrentOptions();

        return base.OnConnectedAsync();
    }

    public override async Task<Task> OnDisconnectedAsync(Exception? exception)
    {
        var currentUmbUser = this.Context.User?.GetUmbracoIdentity();
        var currentUserKey = currentUmbUser?.GetUserKey();

        try
        {
            if (currentUserKey.HasValue)
            {
                await CleanUpPendingRingOnDisconnectAsync(currentUserKey.Value);
                await CleanUpCallOnDisconnectAsync(currentUserKey.Value);
            }

            await _autoLockService.ReleaseConnectionAsync(this.Context.ConnectionId);
        }
        finally
        {
            await RemoveUserFromListOfConnectedUsersAsync();
        }

        return base.OnDisconnectedAsync(exception);
    }

    // ── WebRTC Calling Hub Methods (client → server) ──────────────────────

    /// <summary>Starts a call to the target user, or replies CallBusy when the caller is already ringing or either party is in a call.</summary>
    public async Task SendCallOfferAsync(Guid targetUserKey, string sdpOffer)
    {
        var currentUmbUser = this.Context.User?.GetUmbracoIdentity();
        var callerKey = currentUmbUser?.GetUserKey();
        var callerName = currentUmbUser?.Name ?? "Unknown";

        if (!callerKey.HasValue) return;

        if (_pendingRings.ContainsKey(callerKey.Value) || ActiveCalls.ContainsKey(callerKey.Value))
        {
            // Also stops the caller's earlier ring, whose Task.Delay would otherwise run on until the timeout
            CancelRingTimeout(callerKey.Value);
            await Clients.Caller.CallBusy();
            return;
        }

        if (ActiveCalls.ContainsKey(targetUserKey))
        {
            await Clients.Caller.CallBusy();
            return;
        }

        var targetConnections = GetConnectionsForUser(targetUserKey);
        if (targetConnections.Length == 0) return;

        await Clients.Clients(targetConnections).ReceiveCallOffer(callerKey.Value, callerName, sdpOffer);

        await PublishCallInitiatedAsync(callerKey.Value, callerName, targetUserKey);

        var cts = new CancellationTokenSource();
        _pendingRings[callerKey.Value] = (targetUserKey, cts);
        _pendingRingByCallee[targetUserKey] = callerKey.Value;
        _ = HandleRingTimeoutAsync(callerKey.Value, targetUserKey, callerName, cts.Token);
    }

    /// <summary>Called by the callee to accept a call; relays the SDP answer to the caller.</summary>
    public async Task SendCallAnswerAsync(Guid callerUserKey, string sdpAnswer)
    {
        var currentUmbUser = this.Context.User?.GetUmbracoIdentity();
        var calleeKey = currentUmbUser?.GetUserKey();

        if (!calleeKey.HasValue) return;

        CancelRingTimeout(callerUserKey);

        ActiveCalls[callerUserKey] = calleeKey.Value;
        ActiveCalls[calleeKey.Value] = callerUserKey;

        CallOriginator[callerUserKey] = callerUserKey;
        CallOriginator[calleeKey.Value] = callerUserKey;

        var callerConnections = GetConnectionsForUser(callerUserKey);
        if (callerConnections.Length > 0)
        {
            await Clients.Clients(callerConnections).ReceiveCallAnswer(sdpAnswer);
        }

        await BroadcastInCallUsersAsync();
    }

    public async Task SendIceCandidateAsync(Guid peerUserKey, string candidate, string? sdpMid, int? sdpMLineIndex)
    {
        var peerConnections = GetConnectionsForUser(peerUserKey);
        if (peerConnections.Length == 0) return;

        await Clients.Clients(peerConnections).ReceiveIceCandidate(candidate, sdpMid, sdpMLineIndex);
    }

    public async Task DeclineCallAsync(Guid callerUserKey)
    {
        CancelRingTimeout(callerUserKey);

        var callerConnections = GetConnectionsForUser(callerUserKey);
        if (callerConnections.Length > 0)
        {
            await Clients.Clients(callerConnections).CallDeclined();
        }

        var currentUmbUser = this.Context.User?.GetUmbracoIdentity();
        var calleeKey = currentUmbUser?.GetUserKey();
        var calleeName = currentUmbUser?.Name ?? "Unknown";

        if (calleeKey.HasValue)
        {
            await PublishCallDeclinedAsync(callerUserKey, calleeKey.Value, calleeName);
        }
    }

    public async Task EndCallAsync(Guid peerUserKey)
    {
        var currentUmbUser = this.Context.User?.GetUmbracoIdentity();
        var currentUserKey = currentUmbUser?.GetUserKey();

        if (!currentUserKey.HasValue) return;

        var peerConnections = GetConnectionsForUser(peerUserKey);
        if (peerConnections.Length > 0)
        {
            await Clients.Clients(peerConnections).CallEnded();
        }

        ActiveCalls.TryRemove(currentUserKey.Value, out _);
        ActiveCalls.TryRemove(peerUserKey, out _);

        await PublishCallEndedAsync(currentUserKey.Value, peerUserKey);

        await BroadcastInCallUsersAsync();
    }

    // ── Auto Lock Hub Methods (client → server) ───────────────────────────

    /// <summary>Returns false when Auto Lock is disabled, the user may not update the page, it is not a document or it is already locked.</summary>
    [Authorize(Policy = AuthorizationPolicies.SectionAccessContent)]
    public async Task<bool> AcquireAutoLockAsync(Guid contentKey)
    {
        var currentUserKey = this.Context.User?.GetUmbracoIdentity()?.GetUserKey();
        if (!currentUserKey.HasValue) return false;

        var authorization = await _authorizationService.AuthorizeResourceAsync(
            this.Context.User!,
            ContentPermissionResource.WithKeys(ActionUpdate.ActionLetter, contentKey),
            AuthorizationPolicies.ContentPermissionByResource);
        if (!authorization.Succeeded) return false;

        return await _autoLockService.AcquireAsync(contentKey, currentUserKey.Value, this.Context.ConnectionId);
    }

    /// <summary>Returns whether the caller still holds the auto-lock.</summary>
    [Authorize(Policy = AuthorizationPolicies.SectionAccessContent)]
    public async Task<bool> AutoLockHeartbeatAsync(Guid contentKey)
    {
        var currentUserKey = this.Context.User?.GetUmbracoIdentity()?.GetUserKey();
        if (!currentUserKey.HasValue) return false;

        return await _autoLockService.HeartbeatAsync(contentKey, currentUserKey.Value, this.Context.ConnectionId);
    }

    [Authorize(Policy = AuthorizationPolicies.SectionAccessContent)]
    public async Task ReleaseAutoLockAsync(Guid contentKey)
    {
        var currentUserKey = this.Context.User?.GetUmbracoIdentity()?.GetUserKey();
        if (!currentUserKey.HasValue) return;

        await _autoLockService.ReleaseAsync(contentKey, currentUserKey.Value);
    }

    // ── Private Helpers ───────────────────────────────────────────────────

    private static string[] GetConnectionsForUser(Guid userKey)
    {
        if (ConnectedUsers.TryGetValue(userKey, out var connections))
        {
            return connections.ToArray();
        }
        return [];
    }

    private async Task BroadcastInCallUsersAsync()
    {
        var inCallUserKeys = ActiveCalls.Keys.ToArray();
        await Clients.All.ConnectedUsersInCallUpdated(inCallUserKeys);
    }

    private async Task CleanUpCallOnDisconnectAsync(Guid disconnectedUserKey)
    {
        if (!ActiveCalls.TryRemove(disconnectedUserKey, out var peerKey)) return;

        ActiveCalls.TryRemove(peerKey, out _);

        var peerConnections = GetConnectionsForUser(peerKey);
        if (peerConnections.Length > 0)
        {
            await Clients.Clients(peerConnections).CallEnded();
        }

        await PublishCallEndedAsync(disconnectedUserKey, peerKey);

        await BroadcastInCallUsersAsync();
    }

    private async Task CleanUpPendingRingOnDisconnectAsync(Guid disconnectedUserKey)
    {
        if (_pendingRings.TryGetValue(disconnectedUserKey, out var ring))
        {
            var calleeKey = ring.CalleeKey;
            CancelRingTimeout(disconnectedUserKey);

            var calleeConnections = GetConnectionsForUser(calleeKey);
            if (calleeConnections.Length > 0)
            {
                await Clients.Clients(calleeConnections).CallEnded();
            }

            return;
        }

        if (_pendingRingByCallee.TryGetValue(disconnectedUserKey, out var callerKey))
        {
            CancelRingTimeout(callerKey);

            var callerConnections = GetConnectionsForUser(callerKey);
            if (callerConnections.Length > 0)
            {
                await Clients.Clients(callerConnections).CallEnded();
            }
        }
    }

    private async Task HandleRingTimeoutAsync(Guid callerKey, Guid calleeKey, string callerName, CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(_options.CurrentValue.WebRTC.RingTimeoutSeconds), ct);
        }
        catch (OperationCanceledException)
        {
            // Answered, declined or a party disconnected
            return;
        }

        _pendingRings.TryRemove(callerKey, out _);
        _pendingRingByCallee.TryRemove(calleeKey, out _);

        var callerConns = GetConnectionsForUser(callerKey);
        var calleeConns = GetConnectionsForUser(calleeKey);

        if (callerConns.Length > 0)
            await _hubContext.Clients.Clients(callerConns).CallNoAnswer();

        if (calleeConns.Length > 0)
            await _hubContext.Clients.Clients(calleeConns).MissedCall(callerKey, callerName);

        await PublishCallMissedAsync(callerKey, callerName, calleeKey);
    }

    private static void CancelRingTimeout(Guid callerKey)
    {
        if (_pendingRings.TryRemove(callerKey, out var ring))
        {
            _pendingRingByCallee.TryRemove(ring.CalleeKey, out _);
            ring.Cts.Cancel();
            ring.Cts.Dispose();
        }
    }

    private async Task GetLatestLockInfoForNewConnection()
    {
        var currentLocks = await _contentLockService.GetLockOverviewAsync();

        await Clients.Caller.ReceiveLatestContentLocks(currentLocks.Items);
    }

    private async Task AddNewUserToListOfConnectedUsers()
    {
        var currentUmbUser = this.Context.User?.GetUmbracoIdentity();
        var currentUserKey = currentUmbUser?.GetUserKey();

        var connectionId = this.Context.ConnectionId;

        if (currentUserKey.HasValue)
        {
            var userConnections = ConnectedUsers.GetOrAdd(currentUserKey.Value, _ => new ConcurrentHashSet<string>());

            userConnections.TryAdd(connectionId);

            // Only the user's first connection (tab) announces them
            if (userConnections.Count == 1)
            {
                await Clients.Others.UserConnected(currentUserKey.Value);
            }

            await Clients.Caller.ReceiveListOfConnectedUsers(ConnectedUsers.Keys.ToArray());

            await Clients.Caller.ConnectedUsersInCallUpdated(ActiveCalls.Keys.ToArray());
        }
    }

    private async Task RemoveUserFromListOfConnectedUsersAsync()
    {
        var currentUmbUser = this.Context.User?.GetUmbracoIdentity();
        var currentUserKey = currentUmbUser?.GetUserKey();
        var connectionId = this.Context.ConnectionId;

        if (currentUserKey.HasValue && ConnectedUsers.TryGetValue(currentUserKey.Value, out var userConnections))
        {
            userConnections.Remove(connectionId);

            if (userConnections.Count == 0)
            {
                ConnectedUsers.TryRemove(currentUserKey.Value, out _);

                await Clients.All.UserDisconnected(currentUserKey.Value);
            }
        }
    }

    private async Task GetCurrentOptions()
    {
        var currentOptions = _options.CurrentValue;

        await Clients.Caller.ReceiveLatestOptions(currentOptions);
    }
}
