import { UmbContextBase } from "@umbraco-cms/backoffice/class-api";
import { UmbContextToken } from "@umbraco-cms/backoffice/context-api";
import { UmbControllerHost } from "@umbraco-cms/backoffice/controller-api";
import { UmbObjectState } from "@umbraco-cms/backoffice/observable-api";
import { UMB_NOTIFICATION_CONTEXT } from "@umbraco-cms/backoffice/notification";
import { UmbUserItemRepository } from "@umbraco-cms/backoffice/user";
import { CONTENTLOCK_SIGNALR_CONTEXT } from "../globalContexts/contentlock.signalr.context";
import type { WebRTCOptions } from "../interfaces/ContentLockOptions";
import { ContentLockService } from "../api/sdk.gen";

export type CallState = 'idle' | 'calling' | 'incoming' | 'connected';

export interface RemotePeerInfo {
    key: string;
    name: string;
    avatarUrls: string[];
}

interface PendingCallInfo {
    callerKey: string;
    callerName: string;
    sdpOffer: string;
}

export default class ContentLockWebRTCContext extends UmbContextBase {

    // ── Observable State ──────────────────────────────────────────────────

    #callState = new UmbObjectState<CallState>('idle');
    #remotePeer = new UmbObjectState<RemotePeerInfo | undefined>(undefined);
    #isMuted = new UmbObjectState<boolean>(false);

    public callState = this.#callState.asObservable();
    public remotePeer = this.#remotePeer.asObservable();
    public isMuted = this.#isMuted.asObservable();

    // ── Private State ─────────────────────────────────────────────────────

    #userItemRepository = new UmbUserItemRepository(this);

    #peerConnection?: RTCPeerConnection;
    #localStream?: MediaStream;
    #remoteAudioEl?: HTMLAudioElement;
    #ringbackAudio?: HTMLAudioElement;
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    #incomingCallNotificationHandler?: any;
    #pendingCallInfo?: PendingCallInfo;
    #pendingIceCandidates: RTCIceCandidateInit[] = [];
    #callStartTime?: Date;
    #ringSound: string = '/App_Plugins/ContentLock/sounds/ringtone.mp3';
    #ringbackSound: string = '/App_Plugins/ContentLock/sounds/ringtone.mp3';
    #iceServers: RTCIceServer[] = [
        { urls: 'stun:stun.l.google.com:19302' },
        { urls: 'stun:stun.cloudflare.com:3478' },
    ];

    #signalrCtx?: typeof CONTENTLOCK_SIGNALR_CONTEXT.TYPE;
    #notificationCtx?: typeof UMB_NOTIFICATION_CONTEXT.TYPE;

    constructor(host: UmbControllerHost) {
        super(host, CONTENTLOCK_WEBRTC_CONTEXT);

        this.consumeContext(UMB_NOTIFICATION_CONTEXT, (ctx) => {
            this.#notificationCtx = ctx;
        });

        this.consumeContext(CONTENTLOCK_SIGNALR_CONTEXT, (signalrCtx) => {
            if (!signalrCtx) return;

            this.#signalrCtx = signalrCtx;

            // Keep ICE servers and sounds in sync with reactive options
            this.observe(signalrCtx.contentLockOptions, (options) => {
                if (options?.webRTC) {
                    this.#updateIceServers(options.webRTC);
                    if (options.webRTC.sounds?.ringSound) {
                        this.#ringSound = options.webRTC.sounds.ringSound;
                    }
                    if (options.webRTC.sounds?.ringbackSound) {
                        this.#ringbackSound = options.webRTC.sounds.ringbackSound;
                    }
                }
            });

            // Register WebRTC signaling handlers via the SignalR context.
            // addSignalRHandler() queues them internally if the connection is not yet
            // ready and flushes them once it is — no polling required.
            this.#registerSignalRHandlers(signalrCtx);
        });
    }

    // ── Public Methods ────────────────────────────────────────────────────

    /**
     * Initiate an outbound audio call to another backoffice user.
     * @param targetUserKey  GUID of the user to call
     * @param targetUserName Display name (shown in the call widget)
     * @param targetAvatarUrls Avatar image URLs (may be empty, initials used as fallback)
     */
    async initiateCall(targetUserKey: string, targetUserName: string, targetAvatarUrls: string[]) {
        if (this.#callState.getValue() !== 'idle') return;

        this.#remotePeer.setValue({ key: targetUserKey, name: targetUserName, avatarUrls: targetAvatarUrls });
        this.#callState.setValue('calling');

        try {
            const [localStream, iceServers] = await Promise.all([
                navigator.mediaDevices.getUserMedia({ audio: true, video: false }),
                this.#fetchFreshIceServers(),
            ]);
            this.#localStream = localStream;
            this.#peerConnection = this.#createPeerConnection(targetUserKey, iceServers);

            for (const track of this.#localStream.getAudioTracks()) {
                this.#peerConnection.addTrack(track, this.#localStream);
            }

            const offer = await this.#peerConnection.createOffer();
            await this.#peerConnection.setLocalDescription(offer);

            await this.#signalrCtx?.signalrConnection?.invoke('SendCallOfferAsync', targetUserKey, offer.sdp);
            this.#startRingback();
        } catch (err) {
            console.error('[ContentLock WebRTC] Failed to initiate call:', err);
            this.#cleanUpCall();
            this.#showPeekNotification('danger', this.#getMediaErrorMessage(err));
        }
    }

    /**
     * Accept an incoming call offer. Creates a peer connection, generates the SDP answer,
     * and transitions the call to 'connected'.
     */
    async acceptCall() {
        if (!this.#pendingCallInfo) return;

        const { callerKey, callerName, sdpOffer } = this.#pendingCallInfo;

        // Dismiss the incoming call notification
        this.#incomingCallNotificationHandler?.close();
        this.#incomingCallNotificationHandler = undefined;

        // Set remote peer info immediately so the UI can render initials as a fallback,
        // then patch avatarUrls once the repository resolves them.
        this.#remotePeer.setValue({ key: callerKey, name: callerName, avatarUrls: [] });
        this.#userItemRepository.requestItems([callerKey]).then((result) => {
            const urls = result.data?.[0]?.avatarUrls ?? [];
            if (urls.length) {
                this.#remotePeer.setValue({ key: callerKey, name: callerName, avatarUrls: urls });
            }
        });

        try {
            const [localStream, iceServers] = await Promise.all([
                navigator.mediaDevices.getUserMedia({ audio: true, video: false }),
                this.#fetchFreshIceServers(),
            ]);
            this.#localStream = localStream;
            this.#peerConnection = this.#createPeerConnection(callerKey, iceServers);

            for (const track of this.#localStream.getAudioTracks()) {
                this.#peerConnection.addTrack(track, this.#localStream);
            }

            await this.#peerConnection.setRemoteDescription(
                new RTCSessionDescription({ type: 'offer', sdp: sdpOffer })
            );

            // Flush any ICE candidates that arrived before setRemoteDescription
            await this.#flushPendingIceCandidates();

            const answer = await this.#peerConnection.createAnswer();
            await this.#peerConnection.setLocalDescription(answer);

            await this.#signalrCtx?.signalrConnection?.invoke('SendCallAnswerAsync', callerKey, answer.sdp);

            this.#callState.setValue('connected');
            this.#callStartTime = new Date();
        } catch (err) {
            console.error('[ContentLock WebRTC] Failed to accept call:', err);
            // Notify the caller so they are not left stuck in the 'calling' state.
            // SendCallAnswerAsync was never invoked, so ActiveCalls was never registered
            // on the server — only the caller's JS context needs to be unblocked.
            await this.#signalrCtx?.signalrConnection?.invoke('DeclineCallAsync', callerKey);
            this.#cleanUpCall();
            this.#showPeekNotification('danger', this.#getMediaErrorMessage(err));
        }
    }

    /** Decline an incoming call and notify the caller. */
    async declineCall() {
        if (!this.#pendingCallInfo) return;

        await this.#signalrCtx?.signalrConnection?.invoke('DeclineCallAsync', this.#pendingCallInfo.callerKey);

        this.#incomingCallNotificationHandler?.close();
        this.#incomingCallNotificationHandler = undefined;
        this.#pendingCallInfo = undefined;
        this.#callState.setValue('idle');
    }

    /** End the active call and notify the other party. */
    async hangUp() {
        const peerKey = this.#remotePeer.getValue()?.key;
        if (peerKey) {
            await this.#signalrCtx?.signalrConnection?.invoke('EndCallAsync', peerKey);
        }
        this.#cleanUpCall();
    }

    /** Toggle the local microphone mute state. */
    toggleMute() {
        if (!this.#localStream) return;

        const currentlyMuted = this.#isMuted.getValue();
        for (const track of this.#localStream.getAudioTracks()) {
            track.enabled = currentlyMuted; // if muted → enable; if live → disable
        }
        this.#isMuted.setValue(!currentlyMuted);
    }

    /**
     * Switch the active microphone and/or speaker device mid-call.
     * @param micId     deviceId for the microphone (from enumerateDevices)
     * @param speakerId deviceId for the speaker output (from enumerateDevices)
     */
    async setAudioDevices(micId: string, speakerId: string) {
        try {
            const newStream = await navigator.mediaDevices.getUserMedia({
                audio: micId ? { deviceId: { exact: micId } } : true,
                video: false,
            });

            if (this.#peerConnection && this.#localStream) {
                const newTrack = newStream.getAudioTracks()[0];
                const audioSender = this.#peerConnection
                    .getSenders()
                    .find((s) => s.track?.kind === 'audio');
                if (audioSender) {
                    await audioSender.replaceTrack(newTrack);
                }

                // Stop old tracks, replace stream reference
                this.#localStream.getAudioTracks().forEach((t) => t.stop());
                this.#localStream = newStream;

                // Preserve mute state on the new track
                if (this.#isMuted.getValue()) {
                    newTrack.enabled = false;
                }
            } else {
                // No active call — stop the acquired stream immediately so the
                // microphone is not left open with no reference left to close it.
                newStream.getAudioTracks().forEach((t) => t.stop());
                return;
            }

            // Change speaker output device if the browser supports setSinkId
            if (speakerId && this.#remoteAudioEl && 'setSinkId' in this.#remoteAudioEl) {
                await (this.#remoteAudioEl as HTMLAudioElement & { setSinkId(id: string): Promise<void> })
                    .setSinkId(speakerId);
            }
        } catch (err) {
            console.error('[ContentLock WebRTC] Failed to switch audio devices:', err);
        }
    }

    /** Returns the call start time (undefined when not in a call). */
    getCallStartTime(): Date | undefined {
        return this.#callStartTime;
    }

    /**
     * Returns the local MediaStream so the call widget can create an AnalyserNode
     * for the microphone waveform visualisation.
     */
    getLocalStream(): MediaStream | undefined {
        return this.#localStream;
    }

    // ── Private: SignalR Signaling Handlers ───────────────────────────────

    #registerSignalRHandlers(signalrCtx: typeof CONTENTLOCK_SIGNALR_CONTEXT.TYPE) {
        // Incoming call offer from another user
        signalrCtx.addSignalRHandler('ReceiveCallOffer', async (callerKey: string, callerName: string, sdpOffer: string) => {
            this.#pendingCallInfo = { callerKey, callerName, sdpOffer };
            this.#callState.setValue('incoming');
            this.#showIncomingCallNotification(callerKey, callerName);
        });

        // Callee accepted — SDP answer received by the caller
        signalrCtx.addSignalRHandler('ReceiveCallAnswer', async (sdpAnswer: string, fromUserKey: string) => {
            // Only accept an answer to a call we are making, from the user we called
            if (!this.#peerConnection || this.#callState.getValue() !== 'calling') return;
            if (!this.#isSameUser(fromUserKey, this.#remotePeer.getValue()?.key)) return;

            this.#stopRingback();

            await this.#peerConnection.setRemoteDescription(
                new RTCSessionDescription({ type: 'answer', sdp: sdpAnswer })
            );
            await this.#flushPendingIceCandidates();

            this.#callState.setValue('connected');
            this.#callStartTime = new Date();
        });

        // ICE candidate from the remote peer
        signalrCtx.addSignalRHandler('ReceiveIceCandidate', async (candidate: string, sdpMid: string | null, sdpMLineIndex: number | null, fromUserKey: string) => {
            // Only accept candidates from the user in our call (or the caller of a call we are being offered)
            const expectedPeerKey = this.#remotePeer.getValue()?.key ?? this.#pendingCallInfo?.callerKey;
            if (!this.#isSameUser(fromUserKey, expectedPeerKey)) return;

            const init: RTCIceCandidateInit = {
                candidate,
                sdpMid: sdpMid ?? undefined,
                sdpMLineIndex: sdpMLineIndex ?? undefined,
            };

            if (this.#peerConnection?.remoteDescription) {
                await this.#peerConnection.addIceCandidate(new RTCIceCandidate(init));
            } else {
                // Buffer until setRemoteDescription has been called
                this.#pendingIceCandidates.push(init);
            }
        });

        // Callee declined the call
        signalrCtx.addSignalRHandler('CallDeclined', () => {
            const peerName = this.#remotePeer.getValue()?.name ?? 'User';
            this.#cleanUpCall();
            this.#showPeekNotification('default', `${peerName} declined the call`);
        });

        // Other party ended or dropped the call
        signalrCtx.addSignalRHandler('CallEnded', () => {
            this.#cleanUpCall();
            this.#showPeekNotification('default', 'Call ended');
        });

        // Target user is already in another call
        signalrCtx.addSignalRHandler('CallBusy', () => {
            const peerName = this.#remotePeer.getValue()?.name ?? 'User';
            this.#cleanUpCall();
            this.#showPeekNotification('warning', `${peerName} is currently on another call`);
        });

        // Ring timeout expired — callee never answered (received by the caller)
        signalrCtx.addSignalRHandler('CallNoAnswer', () => {
            const peerName = this.#remotePeer.getValue()?.name ?? 'User';
            this.#cleanUpCall();
            this.#showPeekNotification('warning', `${peerName} didn't answer`);
        });

        // Ring timeout expired — this client was the callee who missed the call
        signalrCtx.addSignalRHandler('MissedCall', (_callerKey: string, callerName: string) => {
            this.#incomingCallNotificationHandler?.close();
            this.#incomingCallNotificationHandler = undefined;
            this.#pendingCallInfo = undefined;
            this.#callState.setValue('idle');
            this.#notificationCtx?.stay('warning', {
                data: {
                    headline: 'Missed call',
                    message: `${callerName} tried to call you`,
                },
            });
        });
    }

    /** Compares two user keys (GUIDs), ignoring case. */
    #isSameUser(a: string | undefined, b: string | undefined): boolean {
        return !!a && !!b && a.toLowerCase() === b.toLowerCase();
    }

    // ── Private: TURN Credentials ─────────────────────────────────────────

    /**
     * Fetches fresh ICE servers from the server-side TURN credential provider.
     * Falls back to the options-based ICE servers (STUN + any static TURN) on error
     * or when the provider returns an empty list (e.g. Provider = "None").
     */
    async #fetchFreshIceServers(): Promise<RTCIceServer[]> {
        try {
            const result = await ContentLockService.getTurnCredentials();

            if (result.data && result.data.length > 0) {
                const stunOnly = this.#iceServers.filter(s => !s.username);
                const turn: RTCIceServer[] = result.data.map(s => ({
                    urls: s.urls,
                    username: s.username ?? undefined,
                    credential: s.credential ?? undefined,
                }));
                return [...stunOnly, ...turn];
            }
        } catch {
            console.warn('[ContentLock WebRTC] TURN credential fetch failed, falling back to STUN-only');
        }
        return this.#iceServers;
    }

    // ── Private: WebRTC Peer Connection ───────────────────────────────────

    #createPeerConnection(peerUserKey: string, iceServers: RTCIceServer[]): RTCPeerConnection {
        const pc = new RTCPeerConnection({ iceServers });

        // Relay ICE candidates to the remote peer via SignalR as they are gathered
        pc.onicecandidate = (event) => {
            if (event.candidate) {
                this.#signalrCtx?.signalrConnection?.invoke(
                    'SendIceCandidateAsync',
                    peerUserKey,
                    event.candidate.candidate,
                    event.candidate.sdpMid,
                    event.candidate.sdpMLineIndex
                );
            }
        };

        // Play remote audio track when it arrives from the peer
        pc.ontrack = (event) => {
            if (!this.#remoteAudioEl) {
                this.#remoteAudioEl = Object.assign(document.createElement('audio'), { autoplay: true });
                document.body.appendChild(this.#remoteAudioEl);
            }
            this.#remoteAudioEl.srcObject = event.streams[0];
        };

        return pc;
    }

    async #flushPendingIceCandidates() {
        if (!this.#peerConnection || this.#pendingIceCandidates.length === 0) return;

        // Snapshot and clear atomically before the async loop so that any
        // ReceiveIceCandidate events arriving during the awaits are handled
        // directly (remoteDescription is already set at this point) and cannot
        // be iterated a second time by this flush.
        const candidates = this.#pendingIceCandidates;
        this.#pendingIceCandidates = [];

        for (const init of candidates) {
            await this.#peerConnection.addIceCandidate(new RTCIceCandidate(init));
        }
    }

    // ── Private: Ringback Audio ───────────────────────────────────────────

    #startRingback() {
        try {
            this.#ringbackAudio = Object.assign(new Audio(this.#ringbackSound), { loop: true });
            this.#ringbackAudio.play().catch(() => {
                // Browser may block autoplay — safe to ignore, the UI still shows
            });
        } catch {
            // Audio not critical for the call to function
        }
    }

    #stopRingback() {
        if (this.#ringbackAudio) {
            this.#ringbackAudio.pause();
            this.#ringbackAudio.currentTime = 0;
            this.#ringbackAudio = undefined;
        }
    }

    // ── Private: UI ───────────────────────────────────────────────────────

    #showIncomingCallNotification(callerKey: string, callerName: string) {
        if (!this.#notificationCtx) return;

        this.#incomingCallNotificationHandler = this.#notificationCtx.stay("default", {
            elementName: 'contentlock-incoming-call-notification',
            // eslint-disable-next-line @typescript-eslint/no-explicit-any
            data: { callerKey, callerName, ringSound: this.#ringSound } as any,
        });
    }

    #showPeekNotification(color: 'default' | 'positive' | 'warning' | 'danger', message: string) {
        this.#notificationCtx?.peek(color, { data: { message } });
    }

    #getMediaErrorMessage(err: unknown): string {
        if (err instanceof DOMException) {
            switch (err.name) {
                case 'NotAllowedError':
                case 'PermissionDeniedError':
                    return 'Microphone access was denied. Please allow microphone access in your browser settings and try again.';
                case 'NotFoundError':
                case 'DevicesNotFoundError':
                    return 'No microphone was found. Please connect a microphone and try again.';
                case 'NotReadableError':
                case 'TrackStartError':
                    return 'Your microphone could not be accessed. It may be in use by another application.';
            }
        }
        return 'Failed to start call. Please check your microphone and try again.';
    }

    #cleanUpCall() {
        // Stop ringback tone (caller side)
        this.#stopRingback();

        // Stop local microphone tracks
        this.#localStream?.getAudioTracks().forEach((t) => t.stop());
        this.#localStream = undefined;

        // Close the WebRTC peer connection
        this.#peerConnection?.close();
        this.#peerConnection = undefined;

        // Remove and clean up remote audio element
        if (this.#remoteAudioEl) {
            this.#remoteAudioEl.srcObject = null;
            document.body.removeChild(this.#remoteAudioEl);
            this.#remoteAudioEl = undefined;
        }

        // Dismiss any open incoming call notification
        this.#incomingCallNotificationHandler?.close();
        this.#incomingCallNotificationHandler = undefined;

        // Reset all call state
        this.#pendingCallInfo = undefined;
        this.#pendingIceCandidates = [];
        this.#callStartTime = undefined;
        this.#callState.setValue('idle');
        this.#remotePeer.setValue(undefined);
        this.#isMuted.setValue(false);
    }

    #updateIceServers(webRTC: WebRTCOptions) {
        this.#iceServers = webRTC.stunServers.map((url) => ({ urls: url } as RTCIceServer));
    }

    override async destroy(): Promise<void> {
        const state = this.#callState.getValue();
        if (state === 'incoming') {
            // In 'incoming' state #remotePeer is not yet set — the caller's key lives in
            // #pendingCallInfo instead. Use declineCall() so the caller is notified and
            // not left stuck waiting indefinitely with ringback audio playing.
            await this.declineCall();
        } else if (state !== 'idle') {
            await this.hangUp();
        }
        await super.destroy();
    }
}

export const CONTENTLOCK_WEBRTC_CONTEXT = new UmbContextToken<ContentLockWebRTCContext>('ContentLockWebRTCContext');
