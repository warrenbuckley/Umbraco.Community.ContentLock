import * as path from 'path';
import { test } from '../code/base';
import { Browser, expect, Page } from '@playwright/test';
import { contentLockApi, documentKey, managementApi } from '../code/locking';

// Issue #193: a lock is also enforced on the server, for changes the backoffice doesn't hide (bulk actions, and changes
// that affect pages below the one you're on). These tests check what the editor sees when that happens.
// The rules themselves are tested in ContentLock.Tests.Integration (LockEnforcementTests).
//
// Warren makes the changes; the restricted user holds the locks. Each test adds its own pages below 'Categories', which
// shows its children in a collection view, and removes them afterwards.

const warrenAuthFile = path.join(__dirname, '../playwright/.auth/user.json');
const restrictedAuthFile = path.join(__dirname, '../playwright/.auth/restricted-user.json');

const lockedPage = 'AA Locked page';
const freePage = 'AB Free page';

test.use({
    storageState: warrenAuthFile,
    viewport: { width: 1920, height: 1080 },
});

let categories: string;
let created: Record<string, string>;

test.beforeEach(async ({ page, umbracoApi, browser }) => {
    await page.goto('/umbraco/section/content');
    await page.waitForLoadState('networkidle');
    await umbracoApi.resetContentLocks();

    categories = await documentKey(page, 'Categories');
    const documentType = (await children(page, categories))[0].documentType.id;
    created = {};
    for (const name of [lockedPage, freePage]) {
        created[name] = crypto.randomUUID();
        const response = await managementApi(page, 'POST', 'document', {
            id: created[name],
            parent: { id: categories },
            documentType: { id: documentType },
            template: null,
            values: [],
            variants: [{ culture: null, segment: null, name }],
        });
        expect(response.status(), await response.text()).toBe(201);
    }

    await lockAsRestrictedUser(browser, created[lockedPage]);
});

test.afterEach(async ({ page, umbracoApi }) => {
    await umbracoApi.resetContentLocks();
    for (const key of Object.values(created)) {
        await managementApi(page, 'DELETE', `document/${key}`);
    }
    if (await state(page, categories) === 'Draft') {
        const published = await managementApi(page, 'PUT', `document/${categories}/publish`, { publishSchedules: [{ culture: null }] });
        expect(published.ok()).toBeTruthy();
    }
});

async function children(page: Page, parentKey: string): Promise<Array<any>> {
    const response = await managementApi(page, 'GET', `tree/document/children?parentId=${parentKey}&skip=0&take=100`);
    expect(response.ok()).toBeTruthy();
    return (await response.json()).items;
}

async function state(page: Page, key: string): Promise<string> {
    return (await (await managementApi(page, 'GET', `document/${key}`)).json()).variants[0].state;
}

async function lockAsRestrictedUser(browser: Browser, key: string) {
    const context = await browser.newContext({ storageState: restrictedAuthFile, ignoreHTTPSErrors: true });
    try {
        const restricted = await context.newPage();
        await restricted.goto('/umbraco');
        await restricted.waitForLoadState('networkidle');
        expect((await contentLockApi(restricted, 'GET', `Lock/${key}`)).status()).toBe(200);
    } finally {
        await context.close();
    }
}

async function openWorkspace(page: Page, key: string) {
    await page.goto(`/umbraco/section/content/workspace/document/edit/${key}`);
    await page.waitForLoadState('networkidle');
}

const confirm = (page: Page, label: string) =>
    page.locator('umb-confirm-modal, umb-content-unpublish-modal, umb-document-unpublish-modal').getByRole('button', { name: label, exact: true }).click();

const toast = (page: Page, text: string) => page.locator('uui-toast-notification').filter({ hasText: text });

test.describe('Locks enforced on the server (#193)', () => {

    test('bulk publishing leaves out a page someone else has locked, and says who holds the lock', async ({ page, umbracoUi }) => {
        await openWorkspace(page, categories);
        // This collection shows cards. Clicking a card opens the page, so select the first one with its checkbox (shown on
        // hover). From then on, clicking a card selects it.
        const card = (name: string) => page.locator('uui-card-content-node').filter({ hasText: name });
        await card(lockedPage).hover();
        await card(lockedPage).locator('#select-checkbox').click();
        await card(freePage).click();
        await expect(page.getByText('2 of 9 selected')).toBeVisible();
        await umbracoUi.content.clickPublishSelectedListItems();
        await confirm(page, 'Publish');

        await expect(toast(page, `Can't publish: '${lockedPage}' is locked by Restricted User.`)).toBeVisible();
        await expect.poll(() => state(page, created[freePage])).toBe('Published');
        expect(await state(page, created[lockedPage])).toBe('Draft');
    });

    test('publishing with descendants says which locked pages were skipped', async ({ page, umbracoUi }) => {
        await openWorkspace(page, categories);
        await umbracoUi.content.clickViewMoreOptionsButton();
        await umbracoUi.content.clickPublishWithDescendantsButton();
        await umbracoUi.content.clickIncludeUnpublishedDescendantsToggle();
        await umbracoUi.content.clickPublishWithDescendantsModalButton();

        // Umbraco publishes in the background, so this arrives over SignalR
        const skipped = toast(page, 'Locked pages skipped');
        await expect(skipped).toBeVisible({ timeout: 20000 });
        await expect(skipped).toContainText(`${lockedPage} (locked by Restricted User)`);
        await expect.poll(() => state(page, created[freePage])).toBe('Published');
        expect(await state(page, created[lockedPage])).toBe('Draft');
    });

    test('unpublishing a page above a locked one works, with a warning', async ({ page, umbracoUi }) => {
        await openWorkspace(page, categories);
        await umbracoUi.content.clickViewMoreOptionsButton();
        await umbracoUi.content.clickUnpublishButton();
        await confirm(page, 'Unpublish');

        await expect(toast(page, `'${lockedPage}' is locked by Restricted User.`)).toBeVisible();
        await expect.poll(() => state(page, categories)).toBe('Draft');
    });

    test('moving a page with a locked page below it to the recycle bin is refused, and says who holds the lock', async ({ page, umbracoUi }) => {
        await umbracoUi.content.clickCaretButtonForContentName('Home');
        await umbracoUi.content.clickActionsMenuForContent('Categories');
        await umbracoUi.content.clickTrashActionMenuOption();
        await umbracoUi.content.clickConfirmTrashButton();

        await expect(toast(page, `Can't move to the recycle bin: '${lockedPage}' is locked by Restricted User.`)).toBeVisible();
        expect((await (await managementApi(page, 'GET', `document/${categories}`)).json()).isTrashed).toBe(false);
    });

    test('sorting still works when one of the pages is locked, and the page stays locked', async ({ page, umbracoUi }) => {
        expect((await children(page, categories)).at(-2).id).toBe(created[lockedPage]);

        await umbracoUi.content.clickCaretButtonForContentName('Home');
        await umbracoUi.content.clickActionsMenuForContent('Categories');
        await umbracoUi.content.clickSortChildrenActionMenuOption();
        const dialog = page.locator('uui-modal-sidebar');
        await expect(dialog.getByText(lockedPage)).toBeVisible();
        await dialog.getByRole('button', { name: 'Name' }).click();
        const sorted = page.waitForResponse((r) => new URL(r.url()).pathname === '/umbraco/management/api/v1/document/sort');
        await umbracoUi.content.clickSortButton();
        expect((await sorted).ok()).toBeTruthy();

        // From second last to first
        expect((await children(page, categories))[0].id).toBe(created[lockedPage]);
        await openWorkspace(page, created[lockedPage]);
        await expect(page.locator('contentlock-workspacefooterapp')).toContainText('Restricted User', { timeout: 10000 });
    });
});
