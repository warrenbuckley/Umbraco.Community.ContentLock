import { UmbContextBase } from '@umbraco-cms/backoffice/class-api';
import { UmbContextToken } from '@umbraco-cms/backoffice/context-api';
import { type UmbControllerHost } from '@umbraco-cms/backoffice/controller-api';
import { UMB_DOCUMENT_WORKSPACE_CONTEXT, UmbDocumentWorkspaceContext } from '@umbraco-cms/backoffice/document';
import { UMB_CURRENT_USER_CONTEXT } from '@umbraco-cms/backoffice/current-user';
import { UMB_NOTIFICATION_CONTEXT, UmbNotificationContext } from '@umbraco-cms/backoffice/notification';
import { UmbLocalizationController } from '@umbraco-cms/backoffice/localization-api';
import { jsonStringComparison } from '@umbraco-cms/backoffice/observable-api';
import ContentLockSignalrContext, { CONTENTLOCK_SIGNALR_CONTEXT } from '../globalContexts/contentlock.signalr.context';

export class ContentLockAutoLockContext extends UmbContextBase {

    #docWorkspaceCtx?: UmbDocumentWorkspaceContext;
    #signalRContext?: ContentLockSignalrContext;
    #notificationCtx?: UmbNotificationContext;
    #localize = new UmbLocalizationController(this);

    #enabled = false;
    #heartbeatMs = 60000;
    #lastHeartbeat = 0;
    #heartbeatTimer?: number;
    #unique?: string;
    #currentUserKey?: string;
    #isNodeLocked = false;
    #claim?: { key: string; since: number };
    #lostClaimKey?: string;
    #checkedPersisted?: unknown;

    constructor(host: UmbControllerHost) {
        super(host, CONTENTLOCK_AUTOLOCK_CONTEXT.toString());

        this.consumeContext(UMB_NOTIFICATION_CONTEXT, (notificationCtx) => {
            this.#notificationCtx = notificationCtx;
        });

        this.consumeContext(UMB_CURRENT_USER_CONTEXT, (currentUserCtx) => {
            this.observe(currentUserCtx?.unique, (currentUserKey) => {
                this.#currentUserKey = currentUserKey;
            }, 'contentLockAutoLockCurrentUser');
        });

        this.consumeContext(CONTENTLOCK_SIGNALR_CONTEXT, (signalRContext) => {
            this.#signalRContext = signalRContext;

            this.observe(signalRContext?.EnableAutoLock, (enabled) => {
                this.#enabled = enabled ?? false;
            }, 'contentLockAutoLockEnabled');

            this.observe(signalRContext?.AutoLockHeartbeatSeconds, (seconds) => {
                this.#heartbeatMs = Math.max(5, seconds ?? 60) * 1000;
            }, 'contentLockAutoLockHeartbeat');

            this.observe(signalRContext?.lockUnlockedByUser, (evt) => this.#onUnlockedByOther(evt), 'contentLockAutoLockUnlockedByOther');

            this.#observeLockState();
        });

        this.consumeContext(UMB_DOCUMENT_WORKSPACE_CONTEXT, (docWorkspaceCtx) => {
            this.#docWorkspaceCtx = docWorkspaceCtx;

            this.observe(docWorkspaceCtx?.unique, (unique) => {
                const next = unique ?? undefined;
                if (next === this.#unique) return;

                this.#release();
                this.#unique = next;
                this.#observeLockState();
            }, 'contentLockAutoLockUnique');

            this.observe(docWorkspaceCtx?.data, () => this.#evaluate(), 'contentLockAutoLockData');
        });
    }

    #observeLockState() {
        const key = this.#unique;
        this.#isNodeLocked = false;
        this.observe(key ? this.#signalRContext?.isNodeLocked(key) : undefined, (isLocked) => {
            const wasLocked = this.#isNodeLocked;
            this.#isNodeLocked = isLocked ?? false;
            // Only a real unlock drops the claim, not the replayed initial value when re-observing during an acquire
            if (wasLocked && !this.#isNodeLocked && this.#claim?.key === key) {
                this.#dropClaim();
            }
        }, 'contentLockAutoLockIsLocked');
    }

    #onUnlockedByOther(evt?: { contentKey: string; unlockedByName: string; unlockedByKey: string; at: number }) {
        const claim = this.#claim;
        // The state replays its last event on every (re)subscribe, which may predate this claim
        if (!evt || !claim || evt.contentKey !== claim.key || evt.at < claim.since) return;
        if (evt.unlockedByKey?.toLowerCase() === this.#currentUserKey?.toLowerCase()) return;

        this.#dropClaim();
        this.#notificationCtx?.peek('warning', {
            data: {
                headline: this.#localize.term('contentLockNotification_unlockedByOtherHeader'),
                message: this.#localize.term('contentLockNotification_unlockedByOtherMessage', evt.unlockedByName),
            }
        });
    }

    #evaluate() {
        const docWorkspaceCtx = this.#docWorkspaceCtx;
        if (!docWorkspaceCtx || !this.#unique || docWorkspaceCtx.getIsNew()) return;

        if (this.#claim) {
            // Only a discard (current === persisted) or a save/reload (persisted replaced) can make it clean; a manual revert is caught at the next heartbeat
            const persisted = docWorkspaceCtx.getPersistedData();
            if (docWorkspaceCtx.getData() === persisted || (persisted !== this.#checkedPersisted && !this.#isDirty())) {
                this.#release();
            } else {
                this.#scheduleHeartbeat();
            }
        } else if (this.#enabled && (!this.#isNodeLocked || this.#lostClaimKey === this.#unique) && this.#isDirty()) {
            this.#lostClaimKey = undefined;
            this.#acquire(this.#unique);
        }
    }

    // Not getHasUnpersistedChanges(): it also console.warns both documents whenever they differ
    #isDirty() {
        this.#checkedPersisted = this.#docWorkspaceCtx?.getPersistedData();
        return !jsonStringComparison(this.#checkedPersisted, this.#docWorkspaceCtx?.getData());
    }

    async #acquire(key: string) {
        const connection = this.#signalRContext?.signalrConnection;
        if (!connection) return;

        const claim = this.#claim = { key, since: Date.now() };
        this.#lastHeartbeat = claim.since;
        const acquired = await connection.invoke<boolean>('AcquireAutoLockAsync', key).catch(() => false);

        if (claim === this.#claim) {
            if (!acquired) this.#dropClaim();
        } else if (acquired && this.#claim?.key !== key) {
            // Released or left while acquiring: don't keep a lock nobody tracks; a newer claim on the same key keeps it
            this.#invokeRelease(key);
        }
    }

    #scheduleHeartbeat() {
        if (this.#heartbeatTimer !== undefined) return;
        const delay = Math.max(0, this.#lastHeartbeat + this.#heartbeatMs - Date.now());
        this.#heartbeatTimer = window.setTimeout(() => this.#heartbeat(), delay);
    }

    async #heartbeat() {
        this.#heartbeatTimer = undefined;
        const claim = this.#claim;
        if (!claim) return;

        if (!this.#isDirty()) {
            this.#release();
            return;
        }

        this.#lastHeartbeat = Date.now();
        const held = await this.#signalRContext?.signalrConnection?.invoke<boolean>('AutoLockHeartbeatAsync', claim.key).catch(() => true);
        if (held === false && claim === this.#claim) {
            // The local lock list may have missed the unlock, so the next edit lets the server decide once
            this.#dropClaim();
            this.#lostClaimKey = claim.key;
        }
    }

    #release() {
        const claim = this.#claim;
        if (!claim) return;

        this.#dropClaim();
        this.#invokeRelease(claim.key);
    }

    #dropClaim() {
        this.#claim = undefined;
        window.clearTimeout(this.#heartbeatTimer);
        this.#heartbeatTimer = undefined;
    }

    #invokeRelease(key: string) {
        // If this fails the server still releases it on disconnect or after the inactivity timeout
        this.#signalRContext?.signalrConnection?.invoke('ReleaseAutoLockAsync', key).catch(() => { });
    }

    override destroy(): void {
        this.#release();
        super.destroy();
    }
}

export const api = ContentLockAutoLockContext;

export const CONTENTLOCK_AUTOLOCK_CONTEXT = new UmbContextToken<ContentLockAutoLockContext>('ContentLockAutoLockContext');
