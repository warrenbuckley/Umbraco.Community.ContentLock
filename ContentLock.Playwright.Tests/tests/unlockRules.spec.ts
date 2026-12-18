import * as path from 'path';
import { test } from '../code/base';
import { ConstantHelper } from '@umbraco-cms/acceptance-test-helpers';
import { Browser, expect, Page } from '@playwright/test';
import { contentLockApi, documentKey, lockNode } from '../code/locking';

// Issue #165 — the lock/unlock rules live in IContentLockService, and every refusal comes back as a
// ProblemDetails `type` that the backoffice turns into readable text (previously "[key]" placeholders).
//
// Warren has the Unlocker permission; the restricted user doesn't.
// Some of these refusals can't be reached by clicking (the backoffice hides actions you can't use),
// so those tests call the API directly as each user, like another package or integration would.

const warrenAuthFile = path.join(__dirname, '../playwright/.auth/user.json');
const restrictedAuthFile = path.join(__dirname, '../playwright/.auth/restricted-user.json');

test.use({
    storageState: warrenAuthFile,
    viewport: { width: 1920, height: 1080 },
});

test.beforeEach(async ({ page, umbracoUi, umbracoApi }) => {
    await page.goto('/umbraco');
    await umbracoUi.content.goToSection(ConstantHelper.sections.content);
    await umbracoApi.resetContentLocks();
});

test.afterEach(async ({ umbracoApi }) => {
    await umbracoApi.resetContentLocks();
});

/** Opens the backoffice as the restricted user (no Unlocker permission) in a second browser context. */
async function openAsRestrictedUser(browser: Browser): Promise<Page> {
    const context = await browser.newContext({
        storageState: restrictedAuthFile,
        viewport: { width: 1920, height: 1080 },
        ignoreHTTPSErrors: true,
    });
    const page = await context.newPage();
    await page.goto('/umbraco');
    await page.waitForLoadState('networkidle');
    return page;
}

const toast = (page: Page, text: string) => page.locator('uui-toast-notification').filter({ hasText: text });

async function expectProblem(response: Awaited<ReturnType<typeof contentLockApi>>, type: string) {
    expect(response.status(), await response.text()).toBe(400);
    const problem = await response.json();
    expect(problem.type).toBe(type);
    return problem;
}

test.describe('Unlock rules and error messages (#165)', () => {

    test('a user without the Unlocker permission sees a clear message when bulk unlock is refused', async ({ page, umbracoUi, browser }) => {
        await lockNode(page, umbracoUi, 'Home');

        const restricted = await openAsRestrictedUser(browser);
        try {
            await restricted.goto('/umbraco/section/content/dashboard/content-locks');
            await expect(restricted.getByTestId('contentlock:dashboard:numberoflocks')).toHaveText('1');

            await restricted.getByRole('row').filter({ hasNot: restricted.getByRole('columnheader') }).first().click();
            const refused = restricted.waitForResponse((r) => r.url().includes('/umbraco/contentlock/api/v1/BulkUnlock'));
            await restricted.getByTestId('contentlock:dashboard:unlock').click();
            expect((await (await refused).json()).type).toBe('ContentLock.BulkUnlockDenied');

            // Readable text, not "[invalidPermission]" / "[deniedBulkUnlock]"
            await expect(toast(restricted, "Can't unlock pages")).toBeVisible();
            await expect(toast(restricted, 'You need the Unlocker permission')).toBeVisible();

            // Nothing was unlocked
            await expect(restricted.getByTestId('contentlock:dashboard:numberoflocks')).toHaveText('1');
        } finally {
            await restricted.context().close();
        }
    });

    test("locking a page someone else holds is refused, naming who holds it", async ({ page, browser }) => {
        const about = await documentKey(page, 'About');
        const restricted = await openAsRestrictedUser(browser);
        try {
            expect((await contentLockApi(restricted, 'GET', `Lock/${about}`)).status()).toBe(200);

            const problem = await expectProblem(await contentLockApi(page, 'GET', `Lock/${about}`), 'ContentLock.AlreadyLocked');
            expect(problem.lockedBy).toBe('Restricted User');
            expect(problem.detail).toContain('Restricted User');
        } finally {
            await restricted.context().close();
        }
    });

    test("unlocking someone else's page without the Unlocker permission is refused, and the lock stays", async ({ page, browser }) => {
        const home = await documentKey(page, 'Home');
        expect((await contentLockApi(page, 'GET', `Lock/${home}`)).status()).toBe(200);

        const restricted = await openAsRestrictedUser(browser);
        try {
            const problem = await expectProblem(await contentLockApi(restricted, 'GET', `Unlock/${home}`), 'ContentLock.UnlockDenied');
            expect(problem.lockedBy).toBe('Warren Buckley');

            // Still locked by Warren
            await expectProblem(await contentLockApi(restricted, 'GET', `Lock/${home}`), 'ContentLock.AlreadyLocked');
        } finally {
            await restricted.context().close();
        }
    });

    test('unlocking a page that is not locked is refused, even with the Unlocker permission', async ({ page }) => {
        const home = await documentKey(page, 'Home');

        await expectProblem(await contentLockApi(page, 'GET', `Unlock/${home}`), 'ContentLock.NotLocked');
    });

    test("bulk unlock skips pages that aren't locked and updates other users' screens", async ({ page, browser }) => {
        const home = await documentKey(page, 'Home');
        const about = await documentKey(page, 'About');

        const restricted = await openAsRestrictedUser(browser);
        try {
            expect((await contentLockApi(restricted, 'GET', `Lock/${about}`)).status()).toBe(200);
            await restricted.goto('/umbraco/section/content/dashboard/content-locks');
            await expect(restricted.getByTestId('contentlock:dashboard:numberoflocks')).toHaveText('1');

            // Home isn't locked: it's skipped, and About (the restricted user's lock) is unlocked
            const response = await contentLockApi(page, 'POST', 'BulkUnlock', [home, about]);
            expect(response.status(), await response.text()).toBe(200);

            // The restricted user's dashboard updates live over SignalR
            await expect(restricted.getByTestId('contentlock:dashboard:numberoflocks')).toHaveText('0');
        } finally {
            await restricted.context().close();
        }
    });
});
