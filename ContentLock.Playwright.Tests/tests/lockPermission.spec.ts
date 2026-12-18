import * as path from 'path';
import { test } from '../code/base';
import { ConstantHelper, UiHelpers } from '@umbraco-cms/acceptance-test-helpers';
import { Browser, expect, Page } from '@playwright/test';
import { contentLockApi, documentKey, lockNode, managementApi } from '../code/locking';

// Issue #48 — the Lock permission (ContentLock.Lock).
//
// - Without it, the Lock action is hidden and the server refuses to lock.
// - Releasing your own lock never needs it.
// - It is separate from Unlocker. The "Team Leads" group here has Unlocker but not Lock: they don't edit pages,
//   but they can clear other people's locks.

const warrenAuthFile = path.join(__dirname, '../playwright/.auth/user.json');

const teamLeadAuthFile = path.join(__dirname, '../playwright/.auth/teamlead.json');

const teamLeadsGroup = 'Team Leads (ContentLock E2E)';

test.use({
    storageState: warrenAuthFile,
    viewport: { width: 1920, height: 1080 },
});

/**
 * Sets the Team Leads group's permissions (as Warren, an admin). The group and the team lead user are created once,
 * by the ContentLock.E2E AddTeamLeadTestUser migration; tests don't create users or change passwords, because that
 * revokes sign-in tokens and was slow and flaky on CI.
 */
async function setTeamLeadPermissions(page: Page, permissions: string[]) {
    const groups = await managementApi(page, 'GET', 'user-group?skip=0&take=100');
    expect(groups.ok(), `reading user groups: ${await groups.text()}`).toBeTruthy();
    const group = (await groups.json()).items.find((g: { name: string }) => g.name === teamLeadsGroup);
    expect(group, `the ${teamLeadsGroup} group (created by the ContentLock.E2E migration)`).toBeTruthy();

    const response = await managementApi(page, 'PUT', `user-group/${group.id}`, {
        name: teamLeadsGroup,
        alias: group.alias,
        icon: 'icon-users',
        sections: ['Umb.Section.Content'],
        languages: [],
        hasAccessToAllLanguages: true,
        documentRootAccess: true,
        mediaRootAccess: true,
        fallbackPermissions: ['Umb.Document.Read', ...permissions],
        permissions: [],
    });
    expect(response.ok(), `updating the ${teamLeadsGroup} group: ${await response.text()}`).toBeTruthy();
}

/** Opens the backoffice as the team lead (saved sign-in from auth.teamlead.setup.ts) in a second browser context. */
async function openAsTeamLead(browser: Browser): Promise<Page> {
    const context = await browser.newContext({ storageState: teamLeadAuthFile, viewport: { width: 1920, height: 1080 }, ignoreHTTPSErrors: true });
    const page = await context.newPage();
    await page.goto('/umbraco/section/content');
    await page.waitForLoadState('networkidle');
    return page;
}

const lockAction = (page: Page) => page.getByTestId('entity-action:contentlock.entityaction.document.lock');

async function openActionsMenu(page: Page, name: string) {
    await new UiHelpers(page).content.clickActionsMenuForContent(name);
}

test.beforeEach(async ({ page, umbracoUi, umbracoApi }) => {
    await page.goto('/umbraco');
    await umbracoUi.content.goToSection(ConstantHelper.sections.content);
    await umbracoApi.resetContentLocks();
    await setTeamLeadPermissions(page, ['ContentLock.Unlocker']);
});

test.afterEach(async ({ umbracoApi }) => {
    await umbracoApi.resetContentLocks();
});

test.describe('Lock permission (#48)', () => {

    test('a user with the Lock permission sees the Lock action', async ({ page, umbracoUi }) => {
        // Warren is an Administrator; the migration gave every existing group the Lock permission
        await umbracoUi.content.clickActionsMenuForContent('Home');
        await expect(lockAction(page)).toBeVisible();
    });

    test('a user without the Lock permission does not see the Lock action', async ({ page, browser }) => {
        // With only Read, the team lead would have no actions at all and Umbraco wouldn't show the actions menu.
        // Notifications gives the menu something else to show, so we can tell it opened.
        await setTeamLeadPermissions(page, ['ContentLock.Unlocker', 'Umb.Document.Notifications']);

        const lead = await openAsTeamLead(browser);
        try {
            await openActionsMenu(lead, 'Home');
            // The menu item, not the Notifications button Umbraco sometimes shows as well
            await expect(lead.locator('uui-menu-item[data-mark="entity-action:Umb.EntityAction.Document.Notifications"]')).toBeVisible();
            await expect(lockAction(lead)).toHaveCount(0);
        } finally {
            await lead.context().close();
        }
    });

    test('the server refuses to lock for a user without the Lock permission', async ({ page, browser }) => {
        const home = await documentKey(page, 'Home');
        const lead = await openAsTeamLead(browser);
        try {
            const response = await contentLockApi(lead, 'GET', `Lock/${home}`);
            expect(response.status(), await response.text()).toBe(400);
            expect((await response.json()).type).toBe('ContentLock.LockDenied');

            // Nothing was locked: Warren can still lock it
            expect((await contentLockApi(page, 'GET', `Lock/${home}`)).status()).toBe(200);
        } finally {
            await lead.context().close();
        }
    });

    test("a user with Unlocker but not Lock can still clear other people's locks from the dashboard", async ({ page, umbracoUi, browser }) => {
        await lockNode(page, umbracoUi, 'Home');

        const lead = await openAsTeamLead(browser);
        try {
            await lead.goto('/umbraco/section/content/dashboard/content-locks');
            await expect(lead.getByTestId('contentlock:dashboard:numberoflocks')).toHaveText('1');

            await lead.getByRole('row').filter({ hasNot: lead.getByRole('columnheader') }).first().click();
            const unlocked = lead.waitForResponse((r) => r.url().includes('/umbraco/contentlock/api/v1/BulkUnlock'));
            await lead.getByTestId('contentlock:dashboard:unlock').click();
            expect((await unlocked).status()).toBe(200);

            await expect(lead.getByTestId('contentlock:dashboard:numberoflocks')).toHaveText('0');
        } finally {
            await lead.context().close();
        }
    });

    test('a user can release their own lock after the Lock permission is removed', async ({ page, browser }) => {
        const home = await documentKey(page, 'Home');
        await setTeamLeadPermissions(page, ['ContentLock.Lock']);

        // The team lead locks Home, then signs out of the backoffice
        const before = await openAsTeamLead(browser);
        try {
            expect((await contentLockApi(before, 'GET', `Lock/${home}`)).status()).toBe(200);
        } finally {
            await before.context().close();
        }

        // An admin removes the Lock permission while the page is still locked.
        // This is done while the team lead is signed out: saving a user group while one of its members is signed in
        // sometimes stalled the test server for ~30 s on CI (#176).
        await setTeamLeadPermissions(page, []);

        const lead = await openAsTeamLead(browser);
        try {
            const relock = await contentLockApi(lead, 'GET', `Lock/${home}`);
            expect((await relock.json()).type).toBe('ContentLock.LockDenied');

            // Unlock is still offered for their own lock (and Lock isn't), and it works
            await openActionsMenu(lead, 'Home');
            const unlockItem = lead.locator('uui-menu-item[data-mark="entity-action:contentlock.entityaction.document.unlock"]');
            await expect(unlockItem).toBeVisible();
            await expect(lockAction(lead)).toHaveCount(0);

            const unlocked = lead.waitForResponse((r) => r.url().includes('/umbraco/contentlock/api/v1/Unlock/'));
            await unlockItem.click();
            const response = await unlocked;
            expect(response.status(), await response.text()).toBe(200);
        } finally {
            await lead.context().close();
        }
    });
});
