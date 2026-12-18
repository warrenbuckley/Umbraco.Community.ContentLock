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

const teamLeadsGroup = 'Team Leads (ContentLock E2E)';
const teamLead = { name: 'Team Lead', email: 'teamlead@hackmakedo.com', password: 'password1234' };

test.use({
    storageState: warrenAuthFile,
    viewport: { width: 1920, height: 1080 },
});

/** Sets the Team Leads group's permissions, creating the group and its user the first time. Runs as Warren (an admin). */
async function setTeamLeadPermissions(page: Page, permissions: string[]) {
    const group = {
        name: teamLeadsGroup,
        alias: 'teamLeadsContentLockE2E',
        icon: 'icon-users',
        sections: ['Umb.Section.Content'],
        languages: [],
        hasAccessToAllLanguages: true,
        documentRootAccess: true,
        mediaRootAccess: true,
        fallbackPermissions: ['Umb.Document.Read', ...permissions],
        permissions: [],
    };

    const ok = async (response: Awaited<ReturnType<typeof managementApi>>, what: string) => {
        expect(response.ok(), `${what}: ${await response.text()}`).toBeTruthy();
        return response;
    };
    const idFrom = (response: Awaited<ReturnType<typeof managementApi>>) => response.headers()['location'].split('/').pop()!;

    const groups = (await (await ok(await managementApi(page, 'GET', 'user-group?skip=0&take=100'), 'reading user groups')).json()).items;
    let groupId: string = groups.find((g: { name: string }) => g.name === teamLeadsGroup)?.id;
    if (groupId) {
        await ok(await managementApi(page, 'PUT', `user-group/${groupId}`, group), 'updating the Team Leads group');
    } else {
        groupId = idFrom(await ok(await managementApi(page, 'POST', 'user-group', group), 'creating the Team Leads group'));
    }

    const users = (await (await ok(await managementApi(page, 'GET', `filter/user?skip=0&take=10&filter=${teamLead.email}`), 'finding the team lead')).json()).items;
    const userId: string = users.length > 0
        ? users[0].id
        : idFrom(await ok(await managementApi(page, 'POST', 'user', {
            email: teamLead.email, userName: teamLead.email, name: teamLead.name, kind: 'Default', userGroupIds: [{ id: groupId }],
        }), 'creating the team lead'));

    // Set every time, not only on creation: if an earlier run stopped after creating the user, the password was never set
    await ok(await managementApi(page, 'POST', `user/${userId}/change-password`, { newPassword: teamLead.password }), "setting the team lead's password");
}

/** Logs in as the team lead in a second browser context. */
async function openAsTeamLead(browser: Browser): Promise<Page> {
    // Signed out: newContext would otherwise reuse Warren's storageState from test.use
    const context = await browser.newContext({ storageState: { cookies: [], origins: [] }, viewport: { width: 1920, height: 1080 }, ignoreHTTPSErrors: true });
    const page = await context.newPage();
    const ui = new UiHelpers(page);

    await page.goto('/umbraco');
    await ui.login.enterEmail(teamLead.email);
    await ui.login.enterPassword(teamLead.password);
    await ui.login.clickLoginButton();
    await page.waitForLoadState('networkidle');
    await ui.login.goToSection(ConstantHelper.sections.content, false);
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
    // Each test sets up the Team Leads group and signs in a second user; the first Management API calls on a cold CI server are slow
    test.describe.configure({ timeout: 90_000 });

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
            await expect(lead.getByTestId('entity-action:Umb.EntityAction.Document.Notifications')).toBeVisible();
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
        const about = await documentKey(page, 'About');
        await setTeamLeadPermissions(page, ['ContentLock.Lock']);

        const lead = await openAsTeamLead(browser);
        try {
            expect((await contentLockApi(lead, 'GET', `Lock/${about}`)).status()).toBe(200);

            // An admin removes the Lock permission while the page is still locked
            await setTeamLeadPermissions(page, []);
            const relock = await contentLockApi(lead, 'GET', `Lock/${about}`);
            expect((await relock.json()).type).toBe('ContentLock.LockDenied');

            // Releasing their own lock still works
            const response = await contentLockApi(lead, 'GET', `Unlock/${about}`);
            expect(response.status(), await response.text()).toBe(200);
        } finally {
            await lead.context().close();
        }
    });
});
