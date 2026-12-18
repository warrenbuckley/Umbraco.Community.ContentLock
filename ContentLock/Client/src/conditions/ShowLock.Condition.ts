import type { UmbControllerHost } from '@umbraco-cms/backoffice/controller-api';
import { UmbConditionConfigBase, UmbConditionControllerArguments, UmbExtensionCondition } from "@umbraco-cms/backoffice/extension-api";
import { UmbConditionBase } from '@umbraco-cms/backoffice/extension-registry';
import { observeMultiple } from '@umbraco-cms/backoffice/observable-api';
import { CONTENTLOCK_SIGNALR_CONTEXT } from '../globalContexts/contentlock.signalr.context';
import type ContentLockSignalrContext from '../globalContexts/contentlock.signalr.context';
import { UMB_ENTITY_CONTEXT, UmbEntityUnique } from '@umbraco-cms/backoffice/entity';
import { UMB_CURRENT_USER_CONTEXT } from '@umbraco-cms/backoffice/current-user';
import type { Observable } from '@umbraco-cms/backoffice/external/rxjs';
import { CONTENTLOCK_LOCK_PERMISSION } from '../userpermissions/manifest';

/**
 * Shows the Lock action when the page isn't locked and the current user has the Lock permission.
 *
 * Only the user group-wide permissions (fallbackPermissions) are checked, the same as the server.
 * Per-page permissions aren't supported yet (see issue #173).
 */
export default class ShowLockCondition extends UmbConditionBase<UmbConditionConfigBase> implements UmbExtensionCondition
{
    #unique?: UmbEntityUnique;
    #fallbackPermissions?: Observable<Array<string> | undefined>;
    #signalRCtx?: ContentLockSignalrContext;

    constructor(host: UmbControllerHost, args: UmbConditionControllerArguments<UmbConditionConfigBase>) {
        super(host, args);

        this.consumeContext(UMB_ENTITY_CONTEXT,(entityCtx) => {
            this.observe(entityCtx?.unique, (unique) => {
                this.#unique = unique;
            });
        });

        this.consumeContext(UMB_CURRENT_USER_CONTEXT, (currentUserCtx) => {
            this.#fallbackPermissions = currentUserCtx?.fallbackPermissions;
            this.#observe();
        });

        this.consumeContext(CONTENTLOCK_SIGNALR_CONTEXT , (signalRCtx) => {
            if (!signalRCtx) {
                console.warn('SignalR context is not available.');
                return;
            }
            this.#signalRCtx = signalRCtx;
            this.#observe();
        });
    }

    #observe() {
        // Wait until both contexts are available
        if (!this.#signalRCtx || !this.#fallbackPermissions) {
            return;
        }

        if(!this.#unique) {
            console.warn('Entity unique is not available.');
            return;
        }

        this.observe(
            observeMultiple([this.#signalRCtx.isNodeLocked(this.#unique.toString()), this.#fallbackPermissions]),
            ([isNodeLocked, fallbackPermissions]) => {
                const canLock = fallbackPermissions?.includes(CONTENTLOCK_LOCK_PERMISSION) ?? false;

                // Hide the lock action when the page is already locked, or the user can't lock pages
                this.permitted = !isNodeLocked && canLock;
            },
            '_showLockConditionObserver' // Replaces the observer if a context arrives again
        );
    }
}

export const CONTENTLOCK_SHOW_LOCK_CONDITION_ALIAS = 'contentlock.condition.showLock';
