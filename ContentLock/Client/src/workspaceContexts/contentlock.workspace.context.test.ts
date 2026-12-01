import { expect, fixture } from '@open-wc/testing';
import { html } from '@umbraco-cms/backoffice/external/lit';
import { UmbControllerHostElementMixin } from '@umbraco-cms/backoffice/controller-api';
import { UmbContextProviderController } from '@umbraco-cms/backoffice/context-api';
import { UmbArrayState, UmbObjectState, UmbStringState } from '@umbraco-cms/backoffice/observable-api';
import { UMB_DOCUMENT_WORKSPACE_CONTEXT } from '@umbraco-cms/backoffice/document';
import { UMB_CURRENT_USER_CONTEXT } from '@umbraco-cms/backoffice/current-user';
import { UMB_MODAL_MANAGER_CONTEXT } from '@umbraco-cms/backoffice/modal';
import { CONTENTLOCK_SIGNALR_CONTEXT } from '../globalContexts/contentlock.signalr.context.js';
import { ContentLockWorkspaceContext } from './contentlock.workspace.context.js';

class TestHost extends UmbControllerHostElementMixin(HTMLElement) { }
customElements.define('contentlock-workspace-test-host', TestHost);

type Lock = { key: string; checkedOutBy: string; checkedOutByKey: string };

const realNow = Date.now;
let now = 0;
const flush = () => new Promise(resolve => setTimeout(resolve, 0));

async function setup(locks: Lock[], { hubLast = false } = {}) {
    const host = await fixture<TestHost>(html`<contentlock-workspace-test-host></contentlock-workspace-test-host>`);
    const unique = new UmbStringState<string | undefined>('A');
    const lockState = new UmbArrayState<Lock>(locks, x => x.key);
    const suggestReload = new UmbObjectState<{ contentKey: string; changedByKey: string; at: number } | undefined>(undefined);
    const prompts: Array<{ confirm: () => void }> = [];
    let reloads = 0;
    const writeRules: string[] = [];

    const provide = (token: { toString(): string }, instance: object) =>
        new UmbContextProviderController(host, token as never, { ...instance, getHostElement: () => host } as never);

    provide(UMB_CURRENT_USER_CONTEXT, { unique: new UmbStringState('me').asObservable() });
    provide(UMB_MODAL_MANAGER_CONTEXT, {
        open: () => {
            let confirm = () => { };
            const submitted = new Promise<void>(resolve => { confirm = resolve; });
            prompts.push({ confirm });
            return { onSubmit: () => submitted };
        },
    });
    const provideHub = () => provide(CONTENTLOCK_SIGNALR_CONTEXT, {
        suggestReload: suggestReload.asObservable(),
        isNodeLocked: (key: string) => lockState.asObservablePart(all => all.some(l => l.key === key)),
        isNodeLockedByMe: (key: string, userKey: string) => lockState.asObservablePart(all => all.some(l => l.key === key && l.checkedOutByKey === userKey)),
        getLock: (key: string) => lockState.asObservablePart(all => all.find(l => l.key === key)),
    });
    if (!hubLast) provideHub();
    provide(UMB_DOCUMENT_WORKSPACE_CONTEXT, {
        getEntityType: () => 'document',
        unique: unique.asObservable(),
        variants: new UmbArrayState([{ culture: null, segment: null }], () => 'invariant').asObservable(),
        observe: (source: { subscribe: (cb: (value: unknown) => void) => void }, cb: (value: never) => void) => source.subscribe(cb),
        propertyWriteGuard: { addRule: (rule: { unique: string }) => writeRules.push(rule.unique), removeRule: () => { } },
        readOnlyGuard: { addRules: () => { }, removeRules: () => { } },
        reload: async () => { reloads++; },
    });

    const context = new ContentLockWorkspaceContext(host);
    if (hubLast) provideHub();
    await flush();

    const saved = async (contentKey: string, changedByKey = 'other') => {
        suggestReload.setValue({ contentKey, changedByKey, at: ++now });
        await flush();
    };

    return { context, unique, lockState, prompts, saved, writeRules, reloads: () => reloads };
}

describe('ContentLockWorkspaceContext', () => {
    beforeEach(() => {
        now = 1_000_000;
        Date.now = () => now;
    });

    afterEach(() => {
        Date.now = realNow;
    });

    it('prompts a viewer when someone else saved the locked node', async () => {
        const { prompts, saved, reloads } = await setup([{ key: 'A', checkedOutBy: 'Bob', checkedOutByKey: 'other' }]);

        await saved('A');
        prompts[0].confirm();
        await flush();

        expect(prompts).to.have.length(1);
        expect(reloads()).to.equal(1);
    });

    it('does not prompt the lock holder when a save comes from someone else', async () => {
        const { prompts, saved } = await setup([{ key: 'A', checkedOutBy: 'Me', checkedOutByKey: 'me' }]);

        await saved('A');

        expect(prompts).to.have.length(0);
    });

    it('opens no second prompt while one is open', async () => {
        const { prompts, saved } = await setup([{ key: 'A', checkedOutBy: 'Bob', checkedOutByKey: 'other' }]);

        await saved('A');
        await saved('A');
        expect(prompts).to.have.length(1);

        prompts[0].confirm();
        await flush();
        await saved('A');
        expect(prompts).to.have.length(2);
    });

    it('sets up the lock state and the reload prompt when the SignalR context arrives last', async () => {
        const { context, prompts, saved, writeRules } = await setup([{ key: 'A', checkedOutBy: 'Bob', checkedOutByKey: 'other' }], { hubLast: true });

        expect(context.getIsLocked()).to.equal(true);
        expect(writeRules).to.include('ContentLock-A');

        await saved('A');
        expect(prompts).to.have.length(1);
    });

    it('does not stack lock state observers when set up repeatedly', async () => {
        const { context, lockState, writeRules } = await setup([{ key: 'A', checkedOutBy: 'Bob', checkedOutByKey: 'other' }]);

        await context.checkContentLockState();
        await context.checkContentLockState();
        writeRules.length = 0;
        lockState.appendOne({ key: 'A', checkedOutBy: 'Carl', checkedOutByKey: 'carl' });

        expect(writeRules).to.deep.equal(['ContentLock-A']);
    });

    it('ignores a save of another node that happened before navigating to it', async () => {
        const { unique, prompts, saved } = await setup([{ key: 'B', checkedOutBy: 'Bob', checkedOutByKey: 'other' }]);

        await saved('B');
        now++;
        unique.setValue('B');
        await flush();
        expect(prompts).to.have.length(0);

        await saved('B');
        expect(prompts).to.have.length(1);
    });
});
