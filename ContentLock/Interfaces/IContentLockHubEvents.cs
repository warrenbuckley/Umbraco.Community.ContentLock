using ContentLock.Models.Backoffice;
using ContentLock.Options;

namespace ContentLock.Interfaces;

public interface IContentLockHubEvents
{
    /// <summary>
    /// When a user first connects to SignalR we send them out all the current locks
    /// Further updates are done when another user performs a lock or unlock whilst connected
    /// </summary>
    public Task ReceiveLatestContentLocks(List<ContentLockOverviewItem> currentLocks);

    /// <summary>
    /// Fires when the server receives a lock request from a HTTP API call
    /// And will notify ALL connected clients of the new lock
    /// </summary>
    public Task AddLockToClients(ContentLockOverviewItem lockItem);

    /// <summary>
    /// Removes a lock associated with a specific content item for a user.
    /// </summary>
    /// <param name="contentKey">Identifies the content item from which the lock will be removed.</param>
    public Task RemoveLockToClients(Guid contentKey);

    /// <summary>
    /// Removes one or more locks that comes from the bulk unlock dashboard
    /// </summary>
    /// <param name="contentKeys">Identifies the content items from which the locks will be removed.</param>
    public Task RemoveLocksToClients(IEnumerable<Guid> contentKeys);

    /// <summary>
    /// Sent to a user when work they started in the background, such as publishing with descendants, had to skip pages
    /// that someone else has locked.
    /// </summary>
    public Task ReceiveSkippedLockedPages(List<ContentLockOverviewItem> skippedPages);

    /// <summary>
    /// This is used for E2E testing purposes only
    /// Where the ResetContentLocksAsync method will call this to get clients to remove all locks
    /// </summary>
    public Task RemoveAllLocksToClients();

    public Task UserConnected(Guid? connectedUserKey);

    public Task UserDisconnected(Guid? connectedUserKey);

    public Task ReceiveListOfConnectedUsers(Guid[] connectedUsersKeys);

    /// <summary>
    /// Sends the client-safe subset of the options. Never send <see cref="ContentLockOptions"/> itself:
    /// it contains server-only secrets such as the TURN provider credentials.
    /// </summary>
    public Task ReceiveLatestOptions(ContentLockClientOptions currentOptions);

    // ── WebRTC Calling ──────────────────────────────────────────────────────

    /// <summary>
    /// Sent to a specific user when another user wants to start an audio call with them.
    /// </summary>
    public Task ReceiveCallOffer(Guid callerKey, string callerName, string sdpOffer);

    /// <summary>
    /// Sent back to the caller when the target user accepts the call.
    /// Contains the SDP answer to complete the WebRTC handshake.
    /// </summary>
    /// <param name="sdpAnswer">The callee's SDP answer.</param>
    /// <param name="fromUserKey">The callee who sent it, so the caller can check it is the user they called.</param>
    public Task ReceiveCallAnswer(string sdpAnswer, Guid fromUserKey);

    /// <summary>
    /// Relays a WebRTC ICE candidate between peers during connection establishment.
    /// </summary>
    /// <param name="fromUserKey">The peer who sent the candidate, so the client can check it is the user in its call.</param>
    public Task ReceiveIceCandidate(string candidate, string? sdpMid, int? sdpMLineIndex, Guid fromUserKey);

    /// <summary>
    /// Sent to the caller when the target user declines the incoming call.
    /// </summary>
    public Task CallDeclined();

    /// <summary>
    /// Sent to the remaining party when the other user ends or drops the call.
    /// </summary>
    public Task CallEnded();

    /// <summary>
    /// Sent to a caller when the user they are trying to call is already in another call.
    /// </summary>
    public Task CallBusy();

    /// <summary>
    /// Broadcast to all clients when the set of users currently in a call changes.
    /// Used to update busy indicators in the online users modal.
    /// </summary>
    public Task ConnectedUsersInCallUpdated(Guid[] inCallUserKeys);

    /// <summary>Sent to the CALLER when the ring timeout expires without an answer.</summary>
    public Task CallNoAnswer();

    /// <summary>Sent to the CALLEE when the ring timeout expires. They missed the call.</summary>
    public Task MissedCall(Guid callerKey, string callerName);
}