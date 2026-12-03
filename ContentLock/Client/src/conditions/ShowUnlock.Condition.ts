import type { UmbControllerHost } from '@umbraco-cms/backoffice/controller-api';
import { UmbConditionConfigBase, UmbConditionControllerArguments, UmbExtensionCondition } from "@umbraco-cms/backoffice/extension-api";
import { UmbConditionBase } from '@umbraco-cms/backoffice/extension-registry';
import { observeMultiple } from '@umbraco-cms/backoffice/observable-api';
import { UMB_ENTITY_CONTEXT, UmbEntityContext } from '@umbraco-cms/backoffice/entity';
import { filter, switchMap } from '@umbraco-cms/backoffice/external/rxjs';
import ContentLockSignalrContext, { CONTENTLOCK_SIGNALR_CONTEXT } from '../globalContexts/contentlock.signalr.context';
import { UMB_CURRENT_USER_CONTEXT, UmbCurrentUserContext } from '@umbraco-cms/backoffice/current-user';

export default class ShowUnlockCondition extends UmbConditionBase<UmbConditionConfigBase> implements UmbExtensionCondition
{
    #entityCtx?: UmbEntityContext;
    #currentUserCtx?: UmbCurrentUserContext;
    #signalRCtx?: ContentLockSignalrContext;

    constructor(host: UmbControllerHost, args: UmbConditionControllerArguments<UmbConditionConfigBase>) {
        super(host, args);

        this.consumeContext(UMB_ENTITY_CONTEXT, (entityCtx) => {
            this.#entityCtx = entityCtx;
            this.#observeLockState();
        });

        this.consumeContext(UMB_CURRENT_USER_CONTEXT, (currentUserCtx) => {
            this.#currentUserCtx = currentUserCtx;
            this.#observeLockState();
        });

        this.consumeContext(CONTENTLOCK_SIGNALR_CONTEXT, (signalRCtx) => {
            this.#signalRCtx = signalRCtx;
            this.#observeLockState();
        });
    }

    #observeLockState() {
        const signalRCtx = this.#signalRCtx;
        if (!this.#entityCtx || !this.#currentUserCtx || !signalRCtx) return;

        this.observe(
            observeMultiple([this.#entityCtx.unique, this.#currentUserCtx.unique]).pipe(
                filter(([documentUnique, currentUserUnique]) => !!documentUnique && !!currentUserUnique),
                switchMap(([documentUnique, currentUserUnique]) => signalRCtx.isNodeLockedByMe(documentUnique!.toString(), currentUserUnique!))
            ),
            (isLockedByMe) => {
                // Node is locked by self - show the unlock action
                // Otherwise we hide/remove it
                this.permitted = isLockedByMe;
            },
            'contentLockShowUnlockObserver'
        );
    }
}

export const CONTENTLOCK_SHOW_UNLOCK_CONDITION_ALIAS = 'contentlock.condition.showUnlock';
