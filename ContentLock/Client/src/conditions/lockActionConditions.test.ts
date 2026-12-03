import { expect, fixture } from '@open-wc/testing';
import { html } from '@umbraco-cms/backoffice/external/lit';
import { UmbControllerHostElementMixin } from '@umbraco-cms/backoffice/controller-api';
import { UmbContextProviderController } from '@umbraco-cms/backoffice/context-api';
import { UmbArrayState, UmbStringState } from '@umbraco-cms/backoffice/observable-api';
import { UMB_ENTITY_CONTEXT } from '@umbraco-cms/backoffice/entity';
import { UMB_CURRENT_USER_CONTEXT } from '@umbraco-cms/backoffice/current-user';
import { CONTENTLOCK_SIGNALR_CONTEXT } from '../globalContexts/contentlock.signalr.context.js';
import ShowLockCondition, { CONTENTLOCK_SHOW_LOCK_CONDITION_ALIAS } from './ShowLock.Condition.js';
import ShowUnlockCondition, { CONTENTLOCK_SHOW_UNLOCK_CONDITION_ALIAS } from './ShowUnlock.Condition.js';

class TestHost extends UmbControllerHostElementMixin(HTMLElement) { }
customElements.define('contentlock-conditions-test-host', TestHost);

type Lock = { key: string; checkedOutByKey: string };
type ContextName = 'entity' | 'user' | 'hub';

async function setup(Condition: typeof ShowLockCondition | typeof ShowUnlockCondition, alias: string, order: ContextName[], locks: Lock[]) {
    const host = await fixture<TestHost>(html`<contentlock-conditions-test-host></contentlock-conditions-test-host>`);
    const unique = new UmbStringState<string | null>('A');
    const lockState = new UmbArrayState<Lock>(locks, x => x.key);

    const provide = (token: { toString(): string }, instance: object) =>
        new UmbContextProviderController(host, token as never, { ...instance, getHostElement: () => host } as never);
    const contexts: Record<ContextName, () => void> = {
        entity: () => provide(UMB_ENTITY_CONTEXT, { unique: unique.asObservable() }),
        user: () => provide(UMB_CURRENT_USER_CONTEXT, { unique: new UmbStringState('me').asObservable() }),
        hub: () => provide(CONTENTLOCK_SIGNALR_CONTEXT, {
            isNodeLocked: (key: string) => lockState.asObservablePart(all => all.some(l => l.key === key)),
            isNodeLockedByMe: (key: string, userKey: string) => lockState.asObservablePart(all => all.some(l => l.key === key && l.checkedOutByKey === userKey)),
        }),
    };

    const condition = new Condition(host, { host, config: { alias }, onChange: () => { } } as never);
    for (const name of order) contexts[name]();

    return { condition, unique, lockState };
}

describe('Lock action conditions', () => {
    const realWarn = console.warn;
    let warnings: unknown[] = [];

    beforeEach(() => {
        warnings = [];
        console.warn = (...args: unknown[]) => { warnings.push(args); };
    });

    afterEach(() => {
        console.warn = realWarn;
    });

    describe('ShowLock', () => {
        it('shows Lock for an unlocked node when the SignalR context arrives before the entity', async () => {
            const { condition } = await setup(ShowLockCondition, CONTENTLOCK_SHOW_LOCK_CONDITION_ALIAS, ['hub', 'entity'], []);

            expect(condition.permitted).to.equal(true);
            expect(warnings).to.have.length(0);
        });

        it('follows the lock state and the entity unique', async () => {
            const { condition, unique, lockState } = await setup(ShowLockCondition, CONTENTLOCK_SHOW_LOCK_CONDITION_ALIAS, ['entity', 'hub'], []);

            lockState.appendOne({ key: 'A', checkedOutByKey: 'other' });
            expect(condition.permitted).to.equal(false);

            unique.setValue('B');
            expect(condition.permitted).to.equal(true);
        });
    });

    describe('ShowUnlock', () => {
        it('shows Unlock to the lock holder when the current user arrives last', async () => {
            const { condition } = await setup(ShowUnlockCondition, CONTENTLOCK_SHOW_UNLOCK_CONDITION_ALIAS, ['hub', 'entity', 'user'], [{ key: 'A', checkedOutByKey: 'me' }]);

            expect(condition.permitted).to.equal(true);
            expect(warnings).to.have.length(0);
        });

        it('hides Unlock for a lock held by someone else and follows the entity unique', async () => {
            const { condition, unique } = await setup(ShowUnlockCondition, CONTENTLOCK_SHOW_UNLOCK_CONDITION_ALIAS, ['entity', 'user', 'hub'], [
                { key: 'A', checkedOutByKey: 'other' },
                { key: 'B', checkedOutByKey: 'me' },
            ]);
            expect(condition.permitted).to.equal(false);

            unique.setValue('B');
            expect(condition.permitted).to.equal(true);
        });
    });
});
