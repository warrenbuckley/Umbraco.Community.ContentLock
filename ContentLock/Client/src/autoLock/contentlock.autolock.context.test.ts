import { expect, fixture } from '@open-wc/testing';
import { html } from '@umbraco-cms/backoffice/external/lit';
import { UmbControllerHostElementMixin } from '@umbraco-cms/backoffice/controller-api';
import { UmbContextProviderController } from '@umbraco-cms/backoffice/context-api';
import { UmbArrayState, UmbBooleanState, UmbNumberState, UmbObjectState, UmbStringState } from '@umbraco-cms/backoffice/observable-api';
import { UMB_DOCUMENT_WORKSPACE_CONTEXT } from '@umbraco-cms/backoffice/document';
import { UMB_CURRENT_USER_CONTEXT } from '@umbraco-cms/backoffice/current-user';
import { UMB_NOTIFICATION_CONTEXT } from '@umbraco-cms/backoffice/notification';
import { CONTENTLOCK_SIGNALR_CONTEXT } from '../globalContexts/contentlock.signalr.context.js';
import { ContentLockAutoLockContext } from './contentlock.autolock.context.js';

class TestHost extends UmbControllerHostElementMixin(HTMLElement) { }
customElements.define('contentlock-autolock-test-host', TestHost);

type Doc = { unique: string; title: string; updated: number };

const realNow = Date.now;
const realSetTimeout = window.setTimeout;
const realClearTimeout = window.clearTimeout;
let now = 0;
let timers: Array<{ id: number; at: number; fn: () => void }> = [];
let nextTimerId = 1;

function advance(ms: number) {
    now += ms;
    for (const timer of timers.filter(t => t.at <= now).sort((a, b) => a.at - b.at)) {
        timers = timers.filter(t => t !== timer);
        timer.fn();
    }
}

const flush = () => new Promise(resolve => realSetTimeout(resolve, 0));

function createHub() {
    const locks = new UmbArrayState<{ key: string }>([], x => x.key);
    const unlockedByUser = new UmbObjectState<{ contentKey: string; unlockedByName: string; unlockedByKey: string; at: number } | undefined>(undefined);
    const calls: Array<{ method: string; key: string; reply: (value: boolean) => void }> = [];
    const context = {
        EnableAutoLock: new UmbBooleanState(true).asObservable(),
        AutoLockHeartbeatSeconds: new UmbNumberState(60).asObservable(),
        lockUnlockedByUser: unlockedByUser.asObservable(),
        isNodeLocked: (key: string) => locks.asObservablePart(all => all.some(l => l.key === key)),
        signalrConnection: {
            invoke: (method: string, key: string) => new Promise<boolean>(reply => calls.push({ method, key, reply })),
        },
    };
    const methods = () => calls.map(c => `${c.method}:${c.key}`);
    const pending = (method: string) => calls.filter(c => c.method === method).pop()!;

    // Like the server: AddLockToClients arrives before the acquire result
    async function grant() {
        const call = pending('AcquireAutoLockAsync');
        locks.appendOne({ key: call.key });
        call.reply(true);
        await flush();
    }

    return { locks, unlockedByUser, context, methods, pending, grant };
}

// Counts how often the persisted document is serialised, i.e. how often it is compared in full
function createDocument(key: string) {
    let comparisons = 0;
    const counted = (doc: Doc) => ({ ...doc, toJSON: () => { comparisons++; return { ...doc }; } });
    const copy = (doc: Doc) => ({ unique: doc.unique, title: doc.title, updated: doc.updated });

    const unique = new UmbStringState<string | undefined>(key);
    let persisted: Doc | undefined = counted({ unique: key, title: 'a', updated: 0 });
    const data = new UmbObjectState<Doc | undefined>(copy(persisted));

    const context = {
        getEntityType: () => 'document',
        unique: unique.asObservable(),
        data: data.asObservable(),
        getIsNew: () => false,
        getData: () => data.getValue(),
        getPersistedData: () => persisted,
    };

    return {
        context,
        comparisons: () => comparisons,
        edit: (title: string) => data.update({ title }),
        save: () => {
            persisted = counted({ ...copy(data.getValue()!), updated: now });
            data.setValue(copy(persisted));
        },
        discard: () => data.setValue(persisted),
        // A discard that keeps the persisted object (Umbraco 17.0-17.7 have no resetData()), or retyping the saved text
        revertToSaved: () => data.setValue(copy(persisted!)),
        open: (next: string) => {
            persisted = undefined;
            data.setValue(undefined);
            unique.setValue(next);
            persisted = counted({ unique: next, title: 'a', updated: 0 });
            data.setValue(copy(persisted));
        },
    };
}

async function setup({ hubFirst = true } = {}) {
    const host = await fixture<TestHost>(html`<contentlock-autolock-test-host></contentlock-autolock-test-host>`);
    const hub = createHub();
    const doc = createDocument('A');
    const warnings: unknown[] = [];

    const provide = (token: { toString(): string }, instance: object) =>
        new UmbContextProviderController(host, token as never, { ...instance, getHostElement: () => host } as never);
    provide(UMB_CURRENT_USER_CONTEXT, { unique: new UmbStringState('me').asObservable() });
    provide(UMB_NOTIFICATION_CONTEXT, { peek: (...args: unknown[]) => warnings.push(args) });
    provide(UMB_DOCUMENT_WORKSPACE_CONTEXT, doc.context);
    const provideHub = () => provide(CONTENTLOCK_SIGNALR_CONTEXT, hub.context);

    if (hubFirst) provideHub();
    const context = new ContentLockAutoLockContext(host);
    if (!hubFirst) provideHub();
    await flush();

    return { hub, doc, warnings, context };
}

describe('ContentLockAutoLockContext', () => {
    beforeEach(() => {
        now = 1_000_000;
        timers = [];
        Date.now = () => now;
        window.setTimeout = ((fn: () => void, ms = 0) => {
            const id = nextTimerId++;
            timers.push({ id, at: now + ms, fn });
            return id;
        }) as typeof window.setTimeout;
        window.clearTimeout = ((id?: number) => { timers = timers.filter(t => t.id !== id); }) as typeof window.clearTimeout;
    });

    afterEach(() => {
        Date.now = realNow;
        window.setTimeout = realSetTimeout;
        window.clearTimeout = realClearTimeout;
    });

    it('acquires on the first change and releases once a save made the document clean', async () => {
        const { hub, doc } = await setup();

        doc.edit('b');
        doc.edit('c');
        await hub.grant();
        doc.save();

        expect(hub.methods()).to.deep.equal(['AcquireAutoLockAsync:A', 'ReleaseAutoLockAsync:A']);
    });

    it('releases when the changes are discarded', async () => {
        const { hub, doc } = await setup();

        doc.edit('b');
        await hub.grant();
        doc.discard();

        expect(hub.methods()).to.deep.equal(['AcquireAutoLockAsync:A', 'ReleaseAutoLockAsync:A']);
    });

    it('releases a revert to the saved data within one heartbeat interval', async () => {
        const { hub, doc } = await setup();

        doc.edit('b');
        await hub.grant();
        doc.edit('c');
        doc.revertToSaved();
        advance(60_000);

        expect(hub.methods()).to.deep.equal(['AcquireAutoLockAsync:A', 'ReleaseAutoLockAsync:A']);
    });

    it('releases a revert to the saved data after the last heartbeat already fired', async () => {
        const { hub, doc } = await setup();

        doc.edit('b');
        await hub.grant();
        doc.edit('c');
        advance(60_000);
        hub.pending('AutoLockHeartbeatAsync').reply(true);
        await flush();
        advance(30_000);
        doc.revertToSaved();
        advance(29_999);
        expect(hub.methods()).to.deep.equal(['AcquireAutoLockAsync:A', 'AutoLockHeartbeatAsync:A']);

        advance(1);
        expect(hub.methods()).to.deep.equal(['AcquireAutoLockAsync:A', 'AutoLockHeartbeatAsync:A', 'ReleaseAutoLockAsync:A']);
    });

    it('does not compare the whole document on every keystroke while holding the lock', async () => {
        const { hub, doc } = await setup();

        doc.edit('b');
        await hub.grant();
        const afterAcquire = doc.comparisons();
        for (let i = 0; i < 20; i++) doc.edit(`b${i}`);

        expect(doc.comparisons()).to.equal(afterAcquire);
    });

    it('sends a trailing heartbeat for edits inside the heartbeat window', async () => {
        const { hub, doc } = await setup();

        doc.edit('b');
        await hub.grant();
        advance(10_000);
        doc.edit('c');
        advance(49_000);
        doc.edit('d');
        expect(hub.methods()).to.not.include('AutoLockHeartbeatAsync:A');

        advance(1_000);
        expect(hub.methods().filter(m => m === 'AutoLockHeartbeatAsync:A')).to.have.length(1);

        doc.edit('e');
        advance(59_000);
        expect(hub.methods().filter(m => m === 'AutoLockHeartbeatAsync:A')).to.have.length(1);
        advance(1_000);
        expect(hub.methods().filter(m => m === 'AutoLockHeartbeatAsync:A')).to.have.length(2);
    });

    it('re-acquires on the next edit after a heartbeat reports the lock was lost', async () => {
        const { hub, doc } = await setup();

        doc.edit('b');
        await hub.grant();
        doc.edit('c');
        advance(60_000);
        hub.pending('AutoLockHeartbeatAsync').reply(false);
        await flush();
        doc.edit('d');

        expect(hub.methods()).to.deep.equal(['AcquireAutoLockAsync:A', 'AutoLockHeartbeatAsync:A', 'AcquireAutoLockAsync:A']);
    });

    it('locks a document opened while the previous acquire was still in flight', async () => {
        const { hub, doc } = await setup();

        doc.edit('b');
        doc.open('B');
        await hub.grant();
        doc.edit('b');

        expect(hub.methods()).to.deep.equal([
            'AcquireAutoLockAsync:A',
            'ReleaseAutoLockAsync:A',
            'ReleaseAutoLockAsync:A',
            'AcquireAutoLockAsync:B',
        ]);
    });

    it('stops heartbeating once the document is left', async () => {
        const { hub, doc } = await setup();

        doc.edit('b');
        await hub.grant();
        doc.edit('c');
        doc.open('B');
        advance(120_000);

        expect(hub.methods()).to.deep.equal(['AcquireAutoLockAsync:A', 'ReleaseAutoLockAsync:A']);
    });

    it('follows the lock state when the SignalR context arrives after the document', async () => {
        const { hub, doc } = await setup({ hubFirst: false });

        doc.edit('b');
        await hub.grant();
        hub.locks.remove(['A']);
        doc.edit('c');

        expect(hub.methods()).to.deep.equal(['AcquireAutoLockAsync:A', 'AcquireAutoLockAsync:A']);
    });

    it('does not acquire a node locked by someone else when the SignalR context arrives after the document', async () => {
        const { hub, doc } = await setup({ hubFirst: false });

        hub.locks.appendOne({ key: 'A' });
        doc.edit('b');

        expect(hub.methods()).to.deep.equal([]);
    });

    it('warns about an unlock by another user only when it happened after acquiring', async () => {
        const { hub, doc, warnings } = await setup();

        doc.edit('b');
        await hub.grant();
        hub.unlockedByUser.setValue({ contentKey: 'A', unlockedByName: 'Old', unlockedByKey: 'other', at: now - 1 });
        expect(warnings).to.have.length(0);

        hub.unlockedByUser.setValue({ contentKey: 'A', unlockedByName: 'Bob', unlockedByKey: 'other', at: now + 1 });
        expect(warnings).to.have.length(1);
    });
});
