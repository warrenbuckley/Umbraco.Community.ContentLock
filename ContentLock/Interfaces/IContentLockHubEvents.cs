using ContentLock.Models.Backoffice;
using ContentLock.Options;

namespace ContentLock.Interfaces;

public interface IContentLockHubEvents
{
    /// <summary>Sent to a newly connected client with all current locks.</summary>
    public Task ReceiveLatestContentLocks(List<ContentLockOverviewItem> currentLocks);

    /// <summary>Sent to all clients when a node is locked.</summary>
    public Task AddLockToClients(ContentLockOverviewItem lockItem);

    /// <summary>Sent to all clients when a single node is unlocked.</summary>
    public Task RemoveLockToClients(Guid contentKey);

    /// <summary>Sent to all clients when several nodes are unlocked at once (bulk unlock, delete, recycle bin).</summary>
    public Task RemoveLocksToClients(IEnumerable<Guid> contentKeys);

    /// <summary>Sent on every unlock, before the removal event, naming the user who unlocked.</summary>
    public Task ReceiveLockUnlockedByUser(Guid contentKey, string unlockedByName, Guid unlockedByKey);

    /// <summary>Sent when a locked node is saved; changedByKey is the user who saved it.</summary>
    public Task ReceiveSuggestReload(Guid contentKey, Guid changedByKey);

    /// <summary>E2E test cleanup only.</summary>
    public Task RemoveAllLocksToClients();

    public Task UserConnected(Guid? connectedUserKey);

    public Task UserDisconnected(Guid? connectedUserKey);

    public Task ReceiveListOfConnectedUsers(Guid[] connectedUsersKeys);

    public Task ReceiveLatestOptions(ContentLockOptions currentOptions);

    // ── WebRTC Calling ──────────────────────────────────────────────────────

    /// <summary>Sent to a user when another user wants to start an audio call with them.</summary>
    public Task ReceiveCallOffer(Guid callerKey, string callerName, string sdpOffer);

    /// <summary>Sent to the caller with the SDP answer when the target user accepts the call.</summary>
    public Task ReceiveCallAnswer(string sdpAnswer);

    /// <summary>Relays a WebRTC ICE candidate between peers during connection establishment.</summary>
    public Task ReceiveIceCandidate(string candidate, string? sdpMid, int? sdpMLineIndex);

    /// <summary>Sent to the caller when the target user declines the incoming call.</summary>
    public Task CallDeclined();

    /// <summary>Sent to the remaining party when the other user ends or drops the call.</summary>
    public Task CallEnded();

    /// <summary>Sent to a caller when the user they are trying to call is already in another call.</summary>
    public Task CallBusy();

    /// <summary>Sent to all clients when the set of users currently in a call changes.</summary>
    public Task ConnectedUsersInCallUpdated(Guid[] inCallUserKeys);

    /// <summary>Sent to the CALLER when the ring timeout expires without an answer.</summary>
    public Task CallNoAnswer();

    /// <summary>Sent to the CALLEE when the ring timeout expires. They missed the call.</summary>
    public Task MissedCall(Guid callerKey, string callerName);
}