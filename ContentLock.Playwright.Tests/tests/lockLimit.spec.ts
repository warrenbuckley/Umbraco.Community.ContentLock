import * as path from 'path';
import { test } from '../code/base';
import { ConstantHelper } from '@umbraco-cms/acceptance-test-helpers';
import { expect, Page } from '@playwright/test';
import { lockNode, resetContentLockOptions, setContentLockOptions, tryLockNode } from '../code/locking';
import { closeActionsMenu } from '../code/actionsMenu';

// Issue #138 — ContentLock:LockLimit
// Settings are changed at runtime through the E2E-only options endpoint, so these tests also
// show that the limit is applied without a restart.

const warrenAuthFile = path.join(__dirname, '../playwright/.auth/user.json');

test.use({
    storageState: warrenAuthFile,
    viewport: { width: 1920, height: 1080 },
});

test.beforeEach(async ({ page, umbracoUi, umbracoApi }) => {
    await page.goto('/umbraco');
    await umbracoUi.content.goToSection(ConstantHelper.sections.content);
    await umbracoApi.resetContentLocks();
    // The pages used below are children of Home
    await umbracoUi.content.clickCaretButtonForContentName('Home');
});

test.afterEach(async ({ page, umbracoApi }) => {
    await resetContentLockOptions(page);
    await umbracoApi.resetContentLocks();
});

const toast = (page: Page, text: string) => page.locator('uui-toast-notification').filter({ hasText: text });

// A page is locked when its actions menu offers Unlock instead of Lock
async function expectLocked(page: Page, umbracoUi: any, name: string, locked: boolean) {
    await umbracoUi.content.clickActionsMenuForContent(name);
    // Closed menus stay in the DOM (hidden), so only look at the open one
    const unlock = page.getByTestId('entity-action:contentlock.entityaction.document.unlock').filter({ visible: true });
    const lock = page.getByTestId('entity-action:contentlock.entityaction.document.lock').filter({ visible: true });
    await expect(locked ? unlock : lock, `'${name}' should be ${locked ? 'locked' : 'unlocked'}`).toBeVisible();
    await closeActionsMenu(page);
}

test.describe('Lock limit (#138)', () => {

    test('Reject: locking more pages than the limit is refused with a clear message', async ({ page, umbracoUi }) => {
        await setContentLockOptions(page, {
            'LockLimit:MaxLocksPerUser': '2',
            'LockLimit:WhenLimitReached': 'Reject',
        });

        await lockNode(page, umbracoUi, 'About');
        await lockNode(page, umbracoUi, 'Features');

        const refused = await tryLockNode(page, umbracoUi, 'Contact');
        expect(refused.status()).toBe(400);
        expect((await refused.json()).type).toBe('ContentLock.LockLimitReached');

        await expect(toast(page, 'Lock limit reached')).toBeVisible();
        await expect(toast(page, 'You can lock up to 2 pages at a time')).toBeVisible();

        await expectLocked(page, umbracoUi, 'Contact', false);
        await expectLocked(page, umbracoUi, 'About', true);
        await expectLocked(page, umbracoUi, 'Features', true);
    });

    test('ReleaseOldest: locking past the limit releases your oldest lock', async ({ page, umbracoUi }) => {
        await setContentLockOptions(page, {
            'LockLimit:MaxLocksPerUser': '2',
            'LockLimit:WhenLimitReached': 'ReleaseOldest',
        });

        const oldest = await lockNode(page, umbracoUi, 'About');
        await lockNode(page, umbracoUi, 'Features');

        const newest = await lockNode(page, umbracoUi, 'Contact');
        expect(newest.releasedLocks.map((l: any) => l.key)).toEqual([oldest.key]);

        await expect(toast(page, 'Oldest lock released')).toBeVisible();
        await expect(toast(page, 'your lock on About was released')).toBeVisible();

        await expectLocked(page, umbracoUi, 'About', false);
        await expectLocked(page, umbracoUi, 'Features', true);
        await expectLocked(page, umbracoUi, 'Contact', true);
    });

    test('changing the limit applies straight away, without a restart', async ({ page, umbracoUi }) => {
        await setContentLockOptions(page, { 'LockLimit:MaxLocksPerUser': '1' });
        await lockNode(page, umbracoUi, 'About');
        expect((await tryLockNode(page, umbracoUi, 'Features')).status()).toBe(400);

        // Removing the limit lets the same lock through
        await setContentLockOptions(page, { 'LockLimit:MaxLocksPerUser': '0' });
        await lockNode(page, umbracoUi, 'Features');
    });
});
