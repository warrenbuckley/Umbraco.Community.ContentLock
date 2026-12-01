import type { UmbControllerHost } from '@umbraco-cms/backoffice/controller-api';
import { UmbConditionConfigBase, UmbConditionControllerArguments, UmbExtensionCondition } from "@umbraco-cms/backoffice/extension-api";
import { UmbConditionBase } from '@umbraco-cms/backoffice/extension-registry';
import { UMB_ENTITY_CONTEXT, UmbEntityContext } from '@umbraco-cms/backoffice/entity';
import { filter, switchMap } from '@umbraco-cms/backoffice/external/rxjs';
import ContentLockSignalrContext, { CONTENTLOCK_SIGNALR_CONTEXT } from '../globalContexts/contentlock.signalr.context';

export default class ShowLockCondition extends UmbConditionBase<UmbConditionConfigBase> implements UmbExtensionCondition
{
    #entityCtx?: UmbEntityContext;
    #signalRCtx?: ContentLockSignalrContext;

    constructor(host: UmbControllerHost, args: UmbConditionControllerArguments<UmbConditionConfigBase>) {
        super(host, args);

        this.consumeContext(UMB_ENTITY_CONTEXT, (entityCtx) => {
            this.#entityCtx = entityCtx;
            this.#observeLockState();
        });

        this.consumeContext(CONTENTLOCK_SIGNALR_CONTEXT, (signalRCtx) => {
            this.#signalRCtx = signalRCtx;
            this.#observeLockState();
        });
    }

    #observeLockState() {
        const signalRCtx = this.#signalRCtx;
        if (!this.#entityCtx || !signalRCtx) return;

        this.observe(
            this.#entityCtx.unique.pipe(
                filter((unique) => !!unique),
                switchMap((unique) => signalRCtx.isNodeLocked(unique!.toString()))
            ),
            (isNodeLocked) => {
                // Node is already locked - hide the lock action
                // Otherwise we show it
                this.permitted = !isNodeLocked;
            },
            'contentLockShowLockObserver'
        );
    }
}

export const CONTENTLOCK_SHOW_LOCK_CONDITION_ALIAS = 'contentlock.condition.showLock';
